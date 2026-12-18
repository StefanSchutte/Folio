# Folio Architecture & Design Decisions

## High-Level Module Graph

Every suite module is split into a **UI-agnostic `*.Core` engine** and a **thin `*.UI` Avalonia module**. Sibling modules never reference each other directly — cross-suite workflows (such as exporting a spreadsheet to PDF and opening it in PDF Studio) flow through `Folio.Core` contracts (`IDocumentModule`, `IDocumentConverter`, `IDocumentSession`) composed at startup in `Folio.Desktop`.

```mermaid
flowchart TD
    Shell["Folio.Desktop (DI Host + Shell)"]
    UI["Folio.UI (Themes, Tabs, Ctrl+K Palette)"]
    Core["Folio.Core (Contracts, Undo/Redo, Registries)"]

    PdfUI["Folio.Pdf.UI"]
    PdfCore["Folio.Pdf.Core (Render Scheduler, LRU, Writer, Search)"]

    SheetsUI["Folio.Sheets.UI (Virtualized Grid, Formula Bar)"]
    SheetsCore["Folio.Sheets.Core (Lexer/Parser, AST, DAG, CSV/.fsheet)"]

    DocsUI["Folio.Docs.UI (Split Editor, Live Preview)"]
    DocsCore["Folio.Docs.Core (Markdown AST, Stats, PDF Export)"]

    Shell --> UI
    Shell --> PdfUI
    Shell --> SheetsUI
    Shell --> DocsUI
    UI --> Core
    PdfUI --> PdfCore
    PdfUI --> UI
    PdfCore --> Core
    SheetsUI --> SheetsCore
    SheetsUI --> UI
    SheetsCore --> Core
    DocsUI --> DocsCore
    DocsUI --> UI
    DocsCore --> Core
```

## Key Engineering Decisions (ADRs)

### 1. Single-Consumer Priority Render Scheduler for PDFium
* **Problem:** Google's `PDFium` (wrapped by `PDFtoImage`) is **not thread-safe**. Invoking it concurrently from UI/thread-pool tasks triggers native access violations.
* **Decision:** `PdfRenderScheduler` owns a dedicated background worker thread backed by a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded `LruCache<RenderKey, RenderedPage>` (192 MB default).
* **Result:** Scrolling a multi-hundred-page PDF never freezes the UI, never calls PDFium concurrently (verified by parallel stress test), and stays within a strict RAM budget.

### 2. Pinning `PDFsharp` to `6.2.4`
* **Problem:** `PDFsharp 6.5.0` switched from MIT to dual **AGPL-3.0 / Commercial** licensing and throws `PdfSharpLicenseException` at runtime without a license key.
* **Decision:** Pin `PDFsharp` to `6.2.4` (the final pure MIT release) in `Directory.Packages.props`, keeping the entire dependency tree strictly permissive (MIT / Apache 2.0 / BSD).

### 3. Verified High-DPI Burn-In Redaction (Not a Fake Black Box)
* **Problem:** Drawing a black rectangle over PDF text leaves the underlying text stream copy-pasteable and searchable.
* **Decision:** On save, only pages containing `RedactionAnnotation`s are rendered at 240 DPI (serialized safely through `IPdfRenderScheduler`), masked pixels are permanently zeroed in the BGRA buffer, and those pages are rebuilt as PNG-backed pages — while all untouched pages remain 100% vector. An automated `PdfPig` integration test verifies redacted strings cannot be extracted.

### 4. From-Scratch Formula Engine & Incremental DAG Recalculation
* **Problem:** Wrapping a large spreadsheet library hides algorithmic complexity.
* **Decision:** `Folio.Sheets.Core` implements its own lexer, recursive-descent parser (with operator precedence and right-associative `^`), immutable `record` AST, `DependencyGraph` (Kahn's algorithm topological sort on only the affected subgraph), cycle detection (`#CYCLE!` with automatic recovery when broken), and sparse cell storage.

### 5. Zero-Dependency Markdown AST & Cross-Suite PDF Export
* **Decision:** `Folio.Docs.Core` implements a lightweight, deterministic Markdown block/inline AST parser shared between the live Avalonia `MarkdownPreviewControl` and `DocToPdfConverter` (A4 PDF export via `PDFsharp`). Just like `Folio.Sheets`, it registers an `IDocumentConverter` against `Folio.Core` and never references `Folio.Pdf`.
