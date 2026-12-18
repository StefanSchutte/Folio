# Folio

A modular, cross-platform document suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF Studio**, **Folio Sheets** (from-scratch formula engine + `.xlsx`), **Folio Writer** (Word-style `.docx` editor), **Folio Markdown** (GFM + live preview), and **Folio Photos** (SkiaSharp viewer & editor) inside one extensible, multi-tab shell with **universal printing (`Ctrl+P`)**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Welcome Screen](docs/images/welcome.png)

## Screenshots

| PDF Studio Pro (Multi-Tab) | Folio Sheets Pro |
| :---: | :---: |
| ![PDF Studio Pro](docs/images/pdf-editor-dark.png) | ![Folio Sheets Pro](docs/images/sheets-dark.png) |

| Folio Writer (`.docx`) | Folio Markdown |
| :---: | :---: |
| ![Folio Writer](docs/images/writer-dark.png) | ![Folio Markdown](docs/images/docs-dark.png) |

| Folio Photos (Image Studio) |
| :---: |
| ![Folio Photos](docs/images/photos-dark.png) |

## What's Hard Under the Hood

* **Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Multi-Tab Workspace & Home Tab (`Ctrl+T`):** Open multiple PDFs, spreadsheets, Word docs, and Markdown files side by side. Clicking the **Folio** brand logo or `+` opens a reusable **Home** tab; opening a file or template from it replaces the Home tab in place.
  * **Universal Printing (`Ctrl+P`):** Every module implements `IDocumentSession.PrepareForPrintAsync()` (reusing clean PDFs or exporting temporary print-ready A4 PDFs), dispatched via `IPrintService` (`SystemPrintService`: Windows shell print with viewer fallback, macOS/Linux `lp`).
  * **Command Palette (`Ctrl+K`) & Themes:** Contextual per-session actions via `ISessionCommandContributor`, drag-and-drop file opening, recent files with color-coded badges, and live Dark/Light switching.
* **PDF Studio (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued, Thread-Safe Render Scheduler:** `PDFium` is not thread-safe. `PdfRenderScheduler` serializes rasterization onto a dedicated worker thread using a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded LRU bitmap cache (192 MB default, live hit-rate telemetry).
  * **Non-Destructive Editing & Atomic Save:** Reorder, rotate, delete, merge/insert PDFs, split/extract page ranges (`1-3, 5`), edit document metadata, toggle diagonal watermarks (with opacity control) and `"Page X of Y"` footers, and save atomically via sibling `.folio.tmp` + `File.Move(..., overwrite: true)` with `FlateEncodeMode.BestCompression`.
  * **Search, Outline, Night Mode & Annotations:** `PdfPig`-backed `Ctrl+F` search with rotation-aware normalized bounding boxes, clickable bookmark/outline sidebar (`Pages | Outline`), Night Reading Mode (inverted page rendering), and draggable vector annotations (`Highlight`, `Text`, `Box`, `Ellipse`, `Arrow`, `Ink`, and tilted `Stamp` badges with 6 color swatches).
  * **Exports & Verified True Redaction:** Export any page to PNG, extract all text to `.txt`, and permanently burn in redactions at 240 DPI (zeroing underlying pixels on redacted pages while keeping untouched pages 100% vector — verified by `PdfPig` leak tests).
* **Folio Sheets (`Folio.Sheets.Core` / `UI`):**
  * **From-Scratch Formula Engine (~40 Functions):** Hand-written lexer, recursive-descent parser (standard precedence + right-associative `^`), immutable `record` AST, and evaluator (`SUM`, `AVERAGE`, `MIN`, `MAX`, `MEDIAN`, `LARGE`, `SMALL`, `COUNT`, `COUNTA`, `COUNTIF`, `SUMIF`, `AVERAGEIF`, `IF`, `IFERROR`, `AND`, `OR`, `NOT`, `ROUND`, `FLOOR`, `CEILING`, `ABS`, `SQRT`, `POWER`, `MOD`, `PI`, `TODAY`, `LEN`, `UPPER`, `LOWER`, `TRIM`, `PROPER`, `LEFT`, `RIGHT`, `MID`, `SUBSTITUTE`, `FIND`, `CONCAT`).
  * **Incremental DAG Recalculation:** `DependencyGraph` runs **Kahn's algorithm** topological sort over *only* the affected subgraph, isolating circular references as `#CYCLE!` and recovering automatically when cycles are broken.
  * **Multi-Sheet, Formatting & Real `.xlsx`:** Custom `DrawingContext`-rendered grid (500 × 26, frozen headers, multi-cell range selection, live `Sum · Avg · Min · Max · Count` telemetry, `Ctrl+C`/`Ctrl+V` TSV clipboard, `B`/`I`, alignment, `$`/`%`/`.00` number formats, `Σ` Auto-Sum, column sort A→Z/Z→A, bottom sheet tab bar). Reads/writes real **`.xlsx`** via `ClosedXML` (MIT), RFC-4180 `.csv`, `.fsheet` JSON, and exports to PDF via `SheetToPdfConverter`.
* **Folio Writer (`Folio.Writer.Core` / `UI`):**
  * **Word-Style A4 Paper Canvas:** Block-based rich document editor on a centered A4 sheet (`Title`, `Subtitle`, `Heading 1–3`, `Paragraph`, `Quote`, `Bullet`, `Numbered`, `Divider`, and editable `Table` blocks with dynamic `+ Row` / `+ Column`).
  * **Typography Ribbon & Real `.docx`:** Style/font/size selectors, `B`/`I`/`U`/`S` (`Ctrl+B`/`I`/`U`), alignment, ink color swatches, block reordering, live word/page count, and atomic **OpenXML (`.docx`)** read/write via `DocumentFormat.OpenXml` (MIT) with styles, numbering, and tables — plus A4 PDF export via `WriterToPdfConverter`.
* **Folio Markdown (`Folio.Docs.Core` / `UI`):**
  * **Zero-Dependency GFM AST Parser:** Hand-written block & inline parser producing immutable `record` nodes (headings, paragraphs, bold, italic, strikethrough, links, inline code, GFM tables with inline formatting, task lists, bullet/ordered lists, fenced code blocks, blockquotes, horizontal rules) plus live outline extraction.
  * **Split-Pane Preview & Multi-Format Export:** `Editor | Split | Preview` switcher, collapsible `OUTLINE` sidebar with jump-to-line, formatting toolbar (`Ctrl+B`/`I`), atomic `.md`/`.txt` save, standalone **HTML5** export (`DocToHtmlExporter`), and A4 PDF export (`DocToPdfConverter`).
* **Folio Photos (`Folio.Photos.Core` / `UI`):**
  * **SkiaSharp Non-Destructive Pipeline:** Smooth pointer-centered wheel zoom (`10%–800%`), pan, transparency checkerboard, interactive rule-of-thirds crop, aspect-locked resize, rotate/flip, 5×4 color matrix (`Brightness`, `Contrast`, `Saturation`, `Warmth`, `Grayscale`, `Sepia`, `Invert`), Gaussian blur, one-click presets (`Original`, `Vivid`, `Warm`, `Cool`, `B&W`, `Dramatic`), and undo/redo history.
  * **Live Histogram, EXIF & Folder Browsing:** Strided 64-bin RGB + Luminance histogram, zero-dependency JPEG APP1 EXIF reader (camera make/model, date taken, ISO, exposure, aperture, focal length), sibling folder `<` / `>` arrow-key navigation, atomic format conversion (`.png`, `.jpg`, `.webp`, `.bmp`), and fit-to-page A4 PDF export.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes (including why `PDFsharp` is pinned to `6.2.4`, the final MIT release before `6.5.0` moved to AGPL-3.0/Commercial).

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu) & release.yml (tagged self-contained)
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, module & converter registries
│   ├── Folio.UI/               # Shared Avalonia chrome, Home tab, dark/light themes, SVG icons, Ctrl+K
│   ├── Folio.Desktop/          # Entry point, DI composition root, MainWindow, SystemPrintService
│   └── Modules/
│       ├── Pdf/                # Folio.Pdf.Core + Folio.Pdf.UI
│       ├── Sheets/             # Folio.Sheets.Core + Folio.Sheets.UI
│       ├── Writer/             # Folio.Writer.Core + Folio.Writer.UI
│       ├── Docs/               # Folio.Docs.Core + Folio.Docs.UI
│       └── Photos/             # Folio.Photos.Core + Folio.Photos.UI
└── tests/                      # 75 automated xUnit tests (Core, Pdf, Sheets, Writer, Docs, Photos, Integration)
```

## Roadmap

* [x] **M1.0–M1.6** — Modular suite shell, dark/light themes, `Ctrl+K` palette, PDF viewer, page ops, atomic save, `Ctrl+F` search, annotations, 240-DPI true redaction, CI & release workflows
* [x] **Phase 2** — `Folio.Sheets` (formula AST, DAG engine, cycle detection, `.csv`/`.fsheet`, PDF export)
* [x] **Phase 3** — `Folio.Docs` (zero-dependency Markdown AST, split-pane preview, `.md`/`.txt`, A4 PDF export)
* [x] **v2.0 Expansion** — Home tab (`Ctrl+T`), universal printing (`Ctrl+P`), PDF Studio Pro (stamps, shapes, drag-move, split, night mode, outline, metadata, page numbers, PNG/text export), Sheets Pro (~40 formulas, styles, multi-sheet, `.xlsx`), Markdown Pro (GFM tables, task lists, TOC, HTML5 export), and **Folio Writer** (`.docx`)
* [x] **v2.1 — Folio Photos** — `SkiaSharp`-backed image viewer & non-destructive editor (`.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, histogram, EXIF, presets, crop, resize, folder browsing, format conversion, PDF export)

## Getting Started

Requires **.NET 10 SDK**.

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --sample-sheet --sample-writer --sample-doc --sample-photo` or pass any `.pdf`, `.xlsx`, `.csv`, `.fsheet`, `.docx`, `.md`, `.txt`, `.png`, `.jpg`, `.webp`, `.bmp`, or `.gif` path.
