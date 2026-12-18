# Folio

A modular, cross-platform document suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF Studio**, **Folio Sheets** (from-scratch formula engine), and **Folio Docs** (Markdown + live preview) inside one extensible shell with **0 build warnings** and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Welcome Screen](docs/images/welcome.png)

## Screenshots

| PDF Studio (Dark) | Folio Sheets (Dark) |
| :---: | :---: |
| ![PDF Editor Dark](docs/images/pdf-editor-dark.png) | ![Sheets Dark](docs/images/sheets-dark.png) |

| PDF Studio (Light) | Folio Sheets (Light) |
| :---: | :---: |
| ![PDF Editor Light](docs/images/pdf-editor-light.png) | ![Sheets Light](docs/images/sheets-light.png) |

| Folio Docs (Dark) | Folio Docs (Light) |
| :---: | :---: |
| ![Docs Dark](docs/images/docs-dark.png) | ![Docs Light](docs/images/docs-light.png) |

## What's Hard Under the Hood

* **PDF Studio (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued, Thread-Safe Render Scheduler:** `PDFium` is not thread-safe. `PdfRenderScheduler` serializes all rasterization onto a dedicated worker thread using a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption during rapid scrolling.
  * **Byte-Bounded LRU Bitmap Cache:** `LruCache<TKey, TValue>` caps decoded page memory (192 MB default) with live hit-rate telemetry in the toolbar and automatic eviction on tab close.
  * **Non-Destructive Editing & Atomic Save:** Reorder, rotate, delete, merge/insert PDFs, and diagonal watermarks are applied via reversible `IUndoableCommand`s. Saving writes to a sibling `.folio.tmp` file, closes imported source handles, and swaps atomically via `File.Move(..., overwrite: true)`.
  * **Full-Text Search & Vector Annotations:** `PdfPig`-backed `Ctrl+F` search with rotation-aware normalized bounding boxes, plus `Highlight`, `Text`, `Box`, and `Ink` (freehand/signature) overlays flattened onto the PDF on save.
  * **Verified True Redaction:** Instead of drawing a fake black box, only pages with redactions are rendered at 240 DPI (through the thread-safe scheduler), masked pixels are permanently zeroed, and untouched pages remain 100% vector — verified by automated `PdfPig` leak tests.
* **Folio Docs (`Folio.Docs.Core` / `UI`):**
  * **Zero-Dependency Markdown AST Parser:** Hand-written block & inline parser producing immutable `record` nodes (headings, paragraphs, bold, italic, inline code, bullet/ordered lists, fenced code blocks, blockquotes, horizontal rules) plus live word count and reading-time telemetry.
  * **Split-Pane Live Preview & Formatting:** `Editor | Split | Preview` switcher, formatting toolbar (`H1`, `H2`, `B`, `I`, inline code, lists, quotes), elevated reading-card preview, atomic `.md`/`.txt` save, and `DocToPdfConverter` (exports A4 PDF and opens directly in PDF Studio).
* **Folio Sheets (`Folio.Sheets.Core` / `UI`):**
  * **From-Scratch Formula Engine:** Hand-written lexer, recursive-descent parser (standard precedence + right-associative `^`), immutable `record` AST, and evaluator (`SUM`, `AVERAGE`, `MIN`, `MAX`, `COUNT`, `COUNTA`, `IF`, `ROUND`, `ABS`, `SQRT`, `LEN`, `UPPER`, `LOWER`, `CONCAT`).
  * **Incremental DAG Recalculation:** `DependencyGraph` runs **Kahn's algorithm** topological sort over *only* the affected subgraph, isolating circular references as `#CYCLE!` and automatically recovering when cycles are broken.
  * **Virtualized Grid & Cross-Suite Export:** Custom `DrawingContext`-rendered grid (500 × 26, frozen headers, inline editor, `fx` formula bar), RFC-4180 `.csv` + formula-preserving `.fsheet` JSON serialization, and `SheetToPdfConverter` (exports to PDF and opens directly in PDF Studio with zero coupling between modules).

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes (including why `PDFsharp` is pinned to `6.2.4`, the final MIT release before `6.5.0` moved to AGPL-3.0/Commercial).

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu) & release.yml (tagged self-contained)
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, module & converter registries
│   ├── Folio.UI/               # Shared Avalonia chrome, dark/light themes, SVG icons, Ctrl+K palette
│   ├── Folio.Desktop/          # Entry point, DI composition root, MainWindow
│   └── Modules/
│       ├── Pdf/                # Folio.Pdf.Core + Folio.Pdf.UI
│       ├── Sheets/             # Folio.Sheets.Core + Folio.Sheets.UI
│       └── Docs/               # Folio.Docs.Core + Folio.Docs.UI
└── tests/                      # 59 automated xUnit tests (Core, Pdf, Sheets, Docs, Integration)
```

## Roadmap

* [x] **M1.0–M1.1** — Modular suite shell, multi-tab workspace, dark/light themes, `Ctrl+K` command palette, fast PDF viewer
* [x] **M1.2–M1.5** — Page ops, atomic Save, `Ctrl+F` search, vector annotations, verified 240-DPI true redaction
* [x] **M1.6** — Architecture docs, README screenshots, tagged release workflow
* [x] **Phase 2** — `Folio.Sheets` (from-scratch formula AST, DAG engine, cycle detection, `.csv`/`.fsheet`, PDF export)
* [x] **Phase 3** — `Folio.Docs` (zero-dependency Markdown AST, live split-pane preview, `.md`/`.txt`, A4 PDF export)

## Getting Started

Requires **.NET 10 SDK**.

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --sample-sheet --sample-doc` or pass any `.pdf` / `.csv` / `.fsheet` / `.md` path.
