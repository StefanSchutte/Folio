# Folio

A modular, cross-platform document suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF Studio**, **Folio Sheets**, **Folio Writer (`.docx`)**, **Folio Slides (`.pptx`)**, **Folio Markdown**, **Folio Photos**, **Folio Archive (`.zip`/`.tar.gz`)**, and **Folio Diff (`.diff`/`.patch`)** inside one extensible, multi-tab shell with **universal printing (`Ctrl+P`)**, **unsaved-changes protection**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Welcome Screen](docs/images/welcome.png)

## Screenshots

| PDF Studio Pro (Multi-Tab) | Folio Sheets Pro |
| :---: | :---: |
| ![PDF Studio Pro](docs/images/pdf-editor-dark.png) | ![Folio Sheets Pro](docs/images/sheets-dark.png) |

| Folio Writer (`.docx`) | Folio Markdown |
| :---: | :---: |
| ![Folio Writer](docs/images/writer-dark.png) | ![Folio Markdown](docs/images/docs-dark.png) |

| Folio Photos (Image Studio) | Folio Slides (`.pptx`) |
| :---: | :---: |
| ![Folio Photos](docs/images/photos-dark.png) | ![Folio Slides](docs/images/slides-dark.png) |

| Folio Archive (`.zip` / `.tar.gz`) | Folio Diff (Myers Engine) |
| :---: | :---: |
| ![Folio Archive](docs/images/archive-dark.png) | ![Folio Diff](docs/images/diff-dark.png) |

## What's Hard Under the Hood

* **Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Multi-Tab Workspace & Home Tab (`Ctrl+T`):** Open multiple PDFs, spreadsheets, Word docs, and Markdown files side by side. Clicking the **Folio** brand logo or `+` opens a reusable **Home** tab; opening a file or template from it replaces the Home tab in place.
  * **Universal Printing (`Ctrl+P`):** Every module implements `IDocumentSession.PrepareForPrintAsync()` (reusing clean PDFs or exporting temporary print-ready A4 PDFs), dispatched via `IPrintService` (`SystemPrintService`: Windows shell print with viewer fallback, macOS/Linux `lp`).
  * **Command Palette (`Ctrl+K`), Themes & Close Protection:** Contextual per-session actions via `ISessionCommandContributor`, drag-and-drop file opening, recent files with color-coded badges, live Dark/Light switching, and an unsaved-changes confirmation dialog (`Save` / `Don't Save` / `Cancel`) on tab or window close.
* **PDF Studio (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued, Thread-Safe Render Scheduler:** `PDFium` is not thread-safe. `PdfRenderScheduler` serializes rasterization onto a dedicated worker thread using a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded LRU bitmap cache (192 MB default, live hit-rate telemetry).
  * **Non-Destructive Editing & Atomic Save:** Reorder, rotate, delete, merge/insert PDFs, split/extract page ranges (`1-3, 5`), edit document metadata, toggle diagonal watermarks (with opacity control) and `"Page X of Y"` footers, and save atomically via sibling `.folio.tmp` + `File.Move(..., overwrite: true)` with `FlateEncodeMode.BestCompression`.
  * **Search, Outline, Night Mode, 2-Up & Annotations:** `PdfPig`-backed `Ctrl+F` search with rotation-aware normalized bounding boxes, clickable bookmark/outline sidebar (`Pages | Outline`), **2-Up Facing Pages** spread mode, Night Reading Mode (inverted page rendering), and draggable vector annotations (`Highlight`, `Text`, `Box`, `Ellipse`, `Arrow`, `Ink`, and tilted `Stamp` badges with 6 color swatches).
  * **AcroForm Filler, CropBox, Optimizer & True Redaction:** Read and fill interactive **AcroForm** text & checkbox fields (with `/NeedAppearances` persistence), trim/reset page margins via `CropBox`, run one-click **PDF Optimize / Compress** with byte-savings telemetry, insert draggable image/signature stamps, password-protect PDFs on save, export current or all pages to PNG, extract all text to `.txt`, and permanently burn in redactions at 240 DPI (zeroing underlying pixels on redacted pages while keeping untouched pages 100% vector — verified by `PdfPig` leak tests).
* **Folio Sheets (`Folio.Sheets.Core` / `UI`):**
  * **From-Scratch Formula Engine (45+ Functions + Cross-Sheet Refs):** Hand-written lexer, recursive-descent parser (standard precedence, right-associative `^`, and cross-sheet references like `Sheet2!A1` & `'Q1 Budget'!B2:B6`), immutable `record` AST, and evaluator (`SUM`, `AVERAGE`, `MIN`, `MAX`, `MEDIAN`, `LARGE`, `SMALL`, `COUNT`, `COUNTA`, `COUNTIF`, `SUMIF`, `AVERAGEIF`, `VLOOKUP`, `INDEX`, `MATCH`, `IF`, `IFERROR`, `AND`, `OR`, `NOT`, `ROUND`, `FLOOR`, `CEILING`, `ABS`, `SQRT`, `POWER`, `MOD`, `PI`, `TODAY`, `NOW`, `DATE`, `LEN`, `UPPER`, `LOWER`, `TRIM`, `PROPER`, `LEFT`, `RIGHT`, `MID`, `SUBSTITUTE`, `FIND`, `CONCAT`).
  * **Incremental DAG Recalculation:** `DependencyGraph` runs **Kahn's algorithm** topological sort over *only* the affected subgraph, isolating circular references as `#CYCLE!` and recovering automatically when cycles are broken.
  * **Conditional Formatting, Freeze Row, Live Charts & Real `.xlsx`:** Custom `DrawingContext`-rendered grid (500 × 26, draggable column edge resizing, **Freeze Top Row**, **Conditional Formatting** rules including red→green color-scale heatmaps, multi-cell range selection, live aggregates, `Ctrl+C`/`Ctrl+V` TSV clipboard, `Ctrl+F` Find, `B`/`I`, alignment, text & fill colors, `$`/`%`/`.00` number formats, `Σ` Auto-Sum, undoable row/column insert/delete & sorting, bottom sheet tab bar) plus a collapsible **Live Chart** panel (`Bar`, `Line`, `Pie`). Reads/writes real **`.xlsx`** via `ClosedXML` (MIT), RFC-4180 `.csv`, `.fsheet` JSON, and exports to PDF.
* **Folio Writer (`Folio.Writer.Core` / `UI`):**
  * **Word-Style A4 Paper Canvas:** Block-based rich document editor on a centered A4 sheet (`Title`, `Subtitle`, `Heading 1–3`, `Paragraph`, `Quote`, `Bullet`, `Numbered`, `Divider`, embedded `Image`, and editable `Table` blocks with dynamic `+ Row` / `+ Column`), editable **Running Header & Footer** bands with page-number toggle, and one-click **Auto Table of Contents (TOC)** generation from headings.
  * **Typography Ribbon & Real `.docx`:** Document-level undo/redo (`CommandHistory`), style/font/size/line-spacing selectors, `B`/`I`/`U`/`S` (`Ctrl+B`/`I`/`U`), `Ctrl+F` Find & Replace across both text blocks and table cells, alignment, ink color swatches, block reordering, live word/page count, and atomic **OpenXML (`.docx`)** read/write via `DocumentFormat.OpenXml` (MIT) with styles, numbering, headers/footers (`HeaderPart`/`FooterPart`), embedded images, and tables — plus A4 PDF export with running headers, footers, and `"Page X of Y"`.
* **Folio Markdown (`Folio.Docs.Core` / `UI`):**
  * **Zero-Dependency GFM AST Parser:** Hand-written block & inline parser producing immutable `record` nodes (headings, paragraphs, bold, italic, strikethrough, links, inline code, local images `![alt](src)`, GFM tables with inline formatting, task lists, bullet/ordered lists, fenced code blocks, blockquotes, horizontal rules) plus live outline extraction.
  * **Interactive Preview, Dual-Theme Highlighting & Export:** `Editor | Split | Preview` switcher, clickable **interactive task checkboxes** (syncing `[ ]` ↔ `[x]` directly in source), local relative image preview, light & dark syntax highlighting palettes in fenced code blocks (C#, JSON, JS/TS, Python, SQL, Bash), collapsible `OUTLINE` sidebar with synchronized editor & preview scrolling, `Ctrl+F` Find & Replace, formatting toolbar (`Ctrl+B`/`I`), atomic `.md`/`.txt` save, standalone **HTML5** export, and A4 PDF export.
* **Folio Photos (`Folio.Photos.Core` / `UI`):**
  * **SkiaSharp Non-Destructive Pipeline:** Smooth pointer-centered wheel zoom (`10%–800%`), pan, transparency checkerboard, **Before / After** draggable split-slider comparison, **Auto-Enhance** (2%–98% luminance percentile tone stretching), **Sharpen** (3×3 unsharp-mask convolution) & radial **Vignette**, interactive rule-of-thirds crop with aspect-ratio presets (`Free`, `1:1`, `4:3`, `16:9`) + **Privacy Censor** mosaic blur for selected regions, aspect-locked resize, rotate/flip, 5×4 color matrix (`Brightness`, `Contrast`, `Saturation`, `Warmth`, `Grayscale`, `Sepia`, `Invert`), Gaussian blur, 6 quick presets, and batched undo/redo history.
  * **Live Histogram, EXIF, Folder Browsing & Batch Convert:** Strided 64-bin RGB + Luminance histogram, zero-dependency JPEG APP1 EXIF reader (auto-applying EXIF orientation on open), sibling folder `<` / `>` arrow-key navigation, **Batch Folder Conversion** (folder → WebP/PNG/JPEG), atomic format conversion (`.png`, `.jpg`, `.webp`, `.bmp`), and fit-to-page A4 PDF export.
* **Folio Slides (`Folio.Slides.Core` / `UI`):**
  * **16:9 Presentation Studio & Fullscreen Presenter HUD:** Live scaled left slide-thumbnail rail (add, duplicate, reorder, delete), drag-to-move with **Smart Magnetic Alignment Snap Guides** (live magenta center/edge snapping) & corner-resize canvas, **Z-Order Layering (`Front ↑` / `Back ↓`)**, double-click inline editing, 5 one-click color themes (`Midnight`, `Editorial`, `Emerald`, `Sunset`, `Ocean`), element inspector, speaker notes, and fullscreen **Presenter Mode (`F5`)** featuring a live elapsed timer, slide progress bar, and toggleable **Speaker Notes HUD (`N`)**.
  * **Real `.pptx` & PDF Handouts:** Atomic OpenXML `.pptx` read/write via `DocumentFormat.OpenXml` (MIT) including shapes, images, backgrounds, and speaker notes, plus 16:9 widescreen PDF export via `SlidesToPdfConverter`.
* **Folio Archive (`Folio.Archive.Core` / `UI`):**
  * **Zero-Dependency Archive Explorer & Quick-Preview:** Built strictly on .NET 10's `System.IO.Compression` and `System.Formats.Tar` — browse `.zip`, `.tar`, `.tgz`, and `.tar.gz` archives with breadcrumb navigation, instant search filtering, collapsible **Inline Quick-Preview Pane** (text, code, JSON, CSV, Markdown, and images without extracting), **CRC/Stream Integrity Verification (`Verify`)**, **Pack Folder** into `.zip`/`.tar`/`.tar.gz`, per-entry compression ratios, and live size telemetry.
  * **Zip-Slip Protection, One-Click Open & Atomic Edits:** Every extraction validates resolved canonical targets against the destination root (case-sensitive on Linux/macOS) to block path-traversal attacks. Double-click any contained file to extract to a managed temp directory and open it straight in the matching Folio tab (cleaned up on close), or add/delete `.zip` entries atomically via sibling `.folio.tmp` swap.
* **Folio Diff (`Folio.Diff.Core` / `UI`):**
  * **From-Scratch Myers `O(ND)` Diff & Inline Word Highlights:** Common prefix/suffix trimming, forward-trace shortest edit script with `O(D²)` trimmed snapshots, giant-file fallback guard, **token-level inline word diff highlighting** inside modified lines, **2-Way Interactive Hunk Merge (`← Take` / `Take →`)** with full Undo/Redo, **Recursive Folder Diff (`Folders`)** using SHA-256 content comparison, `Ignore Space` / `Aa` toggles, and `Prev` / `Next` hunk jump navigation.
  * **Text, Code, PDF Comparison & `.patch` Export:** Compare any two text/code files, paste directly in `Edit` mode, or compare two `.pdf` files via `PdfPig` page-by-page text extraction (`--- Page N ---`). Switch between `Side-by-Side`, `Unified`, `Edit`, and `Folders`, swap sides, open existing `.diff`/`.patch` files, and export standard unified `.patch` files.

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
│       ├── Photos/             # Folio.Photos.Core + Folio.Photos.UI
│       ├── Slides/             # Folio.Slides.Core + Folio.Slides.UI
│       ├── Archive/            # Folio.Archive.Core + Folio.Archive.UI
│       └── Diff/               # Folio.Diff.Core + Folio.Diff.UI
└── tests/                      # 115 automated xUnit tests across 10 test assemblies (29 projects total)
```

## Roadmap

* [x] **M1.0–M1.6** — Modular suite shell, dark/light themes, `Ctrl+K` palette, PDF viewer, page ops, atomic save, `Ctrl+F` search, annotations, 240-DPI true redaction, CI & release workflows
* [x] **Phase 2** — `Folio.Sheets` (formula AST, DAG engine, cycle detection, `.csv`/`.fsheet`, PDF export)
* [x] **Phase 3** — `Folio.Docs` (zero-dependency Markdown AST, split-pane preview, `.md`/`.txt`, A4 PDF export)
* [x] **v2.0 Expansion** — Home tab (`Ctrl+T`), universal printing (`Ctrl+P`), PDF Studio Pro (stamps, shapes, drag-move, split, night mode, outline, metadata, page numbers, PNG/text export), Sheets Pro (~40 formulas, styles, multi-sheet, `.xlsx`), Markdown Pro (GFM tables, task lists, TOC, HTML5 export), and **Folio Writer** (`.docx`)
* [x] **v2.1 — Folio Photos** — `SkiaSharp`-backed image viewer & non-destructive editor (`.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, histogram, EXIF, presets, crop, resize, folder browsing, format conversion, PDF export)
* [x] **v3.0 — Refinements & Folio Slides** — Unsaved-changes prompts, PDF password protection / image stamps / batch PNG export, Sheets live charts (`Bar`/`Line`/`Pie`) / `VLOOKUP`+`INDEX`+`MATCH` / colors / undoable row-col ops / `Ctrl+F`, Writer undo/redo / embedded images / line spacing / `Ctrl+F`, Markdown syntax highlighting & Find/Replace, Photos before/after compare / crop ratios / EXIF auto-orient, and **Folio Slides (`.pptx`)** with `F5` fullscreen presenter mode
* [x] **v4.0 — Folio Archive, Folio Diff, Audit & Releases** — Code audit, **Folio Archive** (`.zip`/`.tar`/`.tar.gz`), **Folio Diff** (from-scratch Myers `O(ND)`), 4×2 8-module Welcome grid, Linux `SkiaSharp` ABI & font-locator hardening, live `xvfb-run` Linux smoke-test CI, and self-contained releases (`v4.0.1`)
* [x] **v5.0 — Pro Upgrades Across All 8 Modules (Zero New Packages)** — Diff inline word-level highlighting, 2-way undoable hunk merge & recursive SHA-256 folder diff; Archive inline Quick-Preview pane, integrity verifier & Pack Folder; Sheets cross-sheet formulas (`'Q1 Budget'!B2:B6`), conditional formatting (heatmap/rules), freeze top row & draggable column resize; Docs clickable task checkboxes, local image preview, dual-theme syntax highlighting & synchronized outline scroll; Writer running headers/footers (`.docx` + PDF), auto-TOC & table Find/Replace; Slides magnetic alignment snap guides, Z-order layering & Presenter HUD (timer, progress bar, `N` speaker notes); Photos Sharpen/Vignette, Auto-Enhance, Privacy Censor blur & Batch folder conversion; PDF 2-Up facing pages, CropBox margin trim, AcroForm field filler & PDF Optimizer — **115/115 passing tests**, **0 warnings**

## Download

Pre-built, self-contained executables (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases) (`folio-win-x64.zip` and `folio-linux-x64.tar.gz`).

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any `.pdf`, `.xlsx`, `.csv`, `.fsheet`, `.docx`, `.pptx`, `.md`, `.txt`, `.png`, `.jpg`, `.webp`, `.bmp`, `.gif`, `.zip`, `.tar`, `.tgz`, `.tar.gz`, `.diff`, or `.patch` path.
