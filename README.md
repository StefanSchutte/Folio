# Folio

A modular, cross-platform document suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF**, **Sheets**, **Writer (`.docx`)**, **Slides (`.pptx`)**, **Markdown**, **Photos**, **Archive (`.zip`/`.tar.gz`)**, and **Diff (`.diff`/`.patch`/`.docx`/`.pdf`)** inside one extensible, multi-tab desktop shell with **universal printing (`Ctrl+P`)**, **unsaved-changes protection**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Home](docs/images/welcome.png)

## Screenshots

| PDF | Sheets |
| :---: | :---: |
| ![PDF](docs/images/pdf-editor-dark.png) | ![Sheets](docs/images/sheets-dark.png) |

| Writer (`.docx`) | Markdown |
| :---: | :---: |
| ![Writer](docs/images/writer-dark.png) | ![Markdown](docs/images/docs-dark.png) |

| Photos | Slides (`.pptx`) |
| :---: | :---: |
| ![Photos](docs/images/photos-dark.png) | ![Slides](docs/images/slides-dark.png) |

| Archive (`.zip` / `.tar.gz`) | Diff (Myers Engine) |
| :---: | :---: |
| ![Archive](docs/images/archive-dark.png) | ![Diff](docs/images/diff-dark.png) |

## What's Hard Under the Hood

* **Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Native Desktop Menu Home & Multi-Tab Workspace (`Ctrl+T`):** Sleek two-pane Home menu with left navigation sidebar (`Home`, `New & Templates`, `Apps` quick-launchers, `Open File...`), flat `START NEW` strip, searchable **Recent** file table with **Pin to top**, and reusable Home tab behavior when clicking the **Folio** logo or `+`.
  * **Universal Printing (`Ctrl+P`):** Every module implements `IDocumentSession.PrepareForPrintAsync()` (reusing clean PDFs or exporting temporary print-ready PDFs), dispatched via `IPrintService` (`SystemPrintService`: Windows shell print with viewer fallback, macOS/Linux `lp`).
  * **Command Palette (`Ctrl+K`), Themes & Close Protection:** Contextual per-session actions via `ISessionCommandContributor`, drag-and-drop file opening, live Dark/Light switching, and an unsaved-changes confirmation dialog (`Save` / `Don't Save` / `Cancel`) on tab or window close.
* **PDF (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued, Thread-Safe Render Scheduler:** `PDFium` is not thread-safe. `PdfRenderScheduler` serializes rasterization onto a dedicated worker thread using a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded LRU bitmap cache (192 MB default, live hit-rate telemetry).
  * **E-Signature Studio, Visual Crop, Whiteout & Annotations:** Draw with mouse/stylus or type cursive signatures saved to a local PNG signature library (`SignatureStore`) and stamp them on any page; drag interactive **Visual Crop** rectangles with dim surround mask (`Apply to Page` / `Apply to All Pages`); cover mistakes cleanly with **Whiteout** boxes; plus `Highlight`, `Text`, `Box`, `Ellipse`, `Arrow`, `Ink`, tilted `Stamp` badges, `Ctrl+F` search, bookmark outline, **2-Up Facing Pages**, and Night Reading Mode.
  * **PDF → Editable Word (`.docx`), Bates Numbering, Flatten Copy & Batch Pipeline:** Reconstruct paragraphs & heading hierarchy from PDFs into real `.docx` via `PdfToDocxConverter` (`PdfPig` + `DocumentFormat.OpenXml`), stamp legal **Bates numbers** (`EXH-0001`), export **Flattened** rasterized copies (locking forms & annotations), and run Stirling-style offline **Batch PDF Pipelines** across multiple files (watermark, Bates, page numbers, optimize, password, or merge).
  * **AcroForm Filler, Optimizer & True Redaction:** Read/fill interactive **AcroForm** text & checkbox fields (`/NeedAppearances`), reorder/rotate/delete/merge/split page ranges (`1-3, 5`), password-protect, optimize with byte-savings telemetry, export PNG/text, and permanently burn in 240-DPI redactions (verified by `PdfPig` leak tests).
* **Sheets (`Folio.Sheets.Core` / `UI`):**
  * **From-Scratch Formula Engine (45+ Functions + Live Autocomplete):** Hand-written lexer, recursive-descent parser (standard precedence, right-associative `^`, cross-sheet refs like `Sheet2!A1` & `'Q1 Budget'!B2:B6`), immutable `record` AST, `FormulaCatalog` live autocomplete & syntax tooltip bar, and incremental **Kahn's algorithm DAG** recalculation with `#CYCLE!` isolation and auto-recovery.
  * **AutoFilter, Pivot Summaries, Data Validation & Real `.xlsx`:** Filter rows by column value (`AutoFilter`), generate one-click **Pivot / Group-By Summary** sheets (`SUM`, `AVERAGE`, `COUNT`, `MIN`, `MAX`), attach dropdown **Data Validation** pickers persisted in `.xlsx`, draw **Cell Borders** (`Box` / `Bottom` / `Double`) & **Merge / Unmerge Cells** persisted in `.xlsx`, **Freeze Top Row & Custom Columns**, conditional formatting heatmaps, collapsible **Live Charts** (`Bar`, `Line`, `Pie`), `Ctrl+C`/`Ctrl+V` TSV clipboard, and atomic `.xlsx` (`ClosedXML`), RFC-4180 `.csv`, `.fsheet`, and PDF export.
* **Writer (`Folio.Writer.Core` / `UI`):**
  * **True Inline Rich-Text Runs & Page Setup:** Style selected word spans inside paragraphs (`WriterInlineRun`: bold, italic, underline, strikethrough, text color, highlight) rendered via `RichRunTextBlock` and round-tripped in both `.docx` and exported PDFs; configure **Page Setup** (`A4` / `Letter` / `Legal`, `Portrait` / `Landscape`, `Normal` / `Narrow` / `Wide` margins).
  * **OOXML Review Comments & Mail Merge:** Add, resolve, and delete anchored review comments in a collapsible sidebar (persisted in OOXML `WordprocessingCommentsPart`), and run offline **Mail Merge** from any `.csv` or `.xlsx` data source (`{{Field}}` placeholders → batch `.docx` or `.pdf` outputs).
  * **Word-Style Canvas & Real `.docx`:** Running headers/footers (`HeaderPart`/`FooterPart`) with `"Page X of Y"`, one-click **Auto-TOC**, embedded images, editable tables with dynamic `+ Row` / `+ Column`, table-aware `Ctrl+F` Find & Replace, undo/redo (`CommandHistory`), live word/page count, and atomic OpenXML `.docx` & PDF export.
* **Slides (`Folio.Slides.Core` / `UI`):**
  * **6 Slide Layouts, Native Tables, Alignment & Themes:** Insert slides from 6 layouts (`Title`, `Title & Body`, `Two-Column`, `Comparison`, `Quote`, `Blank`), add and edit native **Tables** (`SlideElementKind.Table`, persisted as OpenXML `<a:tbl>` in `.pptx` and drawn in PDF), align elements (`Left`, `Center`, `Right`, `Middle`), drag with **Smart Magnetic Alignment Snap Guides**, control **Z-Order Layering**, and switch 5 themes in one click.
  * **Fullscreen Presenter Mode (`F5`) with Transitions, Laser Pointer & Pen:** Smooth `Fade` slide transitions, live elapsed timer, progress bar, toggleable **Speaker Notes HUD (`N`)**, live glowing red **Laser Pointer (`L`)**, and freehand **Annotation Pen (`P`, `C` to clear)** — plus atomic `.pptx` and 16:9 PDF export.
* **Markdown (`Folio.Docs.Core` / `UI`):**
  * **Zero-Dependency GFM AST Parser:** Hand-written block & inline parser producing immutable `record` nodes (headings, paragraphs, bold, italic, strikethrough, links, inline code, local images `![alt](src)`, GFM tables, task lists, lists, fenced code blocks, blockquotes, horizontal rules) plus live outline extraction.
  * **Interactive Preview, Dual-Theme Highlighting & Export:** `Editor | Split | Preview` switcher, clickable **interactive task checkboxes**, local relative image preview, light & dark syntax highlighting palettes (C#, JSON, JS/TS, Python, SQL, Bash), collapsible `OUTLINE` sidebar with synced scroll, `Ctrl+F` Find & Replace, standalone **HTML5** export, and A4 PDF export.
* **Photos (`Folio.Photos.Core` / `UI`):**
  * **SkiaSharp Non-Destructive Pipeline:** Smooth pointer-centered wheel zoom (`10%–800%`), pan, transparency checkerboard, **Before / After** split-slider comparison, **Auto-Enhance** (2%–98% luminance percentile), **Sharpen** & radial **Vignette**, aspect-preset crop (`Free`, `1:1`, `4:3`, `16:9`) + **Privacy Censor** mosaic blur, aspect-locked resize, rotate/flip, 5×4 color matrix, Gaussian blur, 6 presets, and batched undo/redo.
  * **Live Histogram, EXIF, Folder Browsing & Batch Convert:** Strided 64-bin RGB + Luminance histogram, zero-dependency JPEG APP1 EXIF reader (auto-orient on open), `<` / `>` folder browsing, **Batch Folder Conversion** (WebP/PNG/JPEG), atomic format conversion, and A4 PDF export.
* **Archive (`Folio.Archive.Core` / `UI`):**
  * **Zero-Dependency Archive Explorer & Quick-Preview:** Built on .NET 10 `System.IO.Compression` and `System.Formats.Tar` — browse `.zip`, `.tar`, `.tgz`, and `.tar.gz` with breadcrumbs, instant search, collapsible **Inline Quick-Preview Pane** (text, code, JSON, CSV, Markdown, images without extracting), **CRC/Stream Integrity Verification**, **Pack Folder**, and live compression telemetry.
  * **Zip-Slip Protection, One-Click Open & Atomic Edits:** Canonical OS-aware path-traversal guard on every extraction, double-click to open contained files straight into the matching Folio tab (temp cleaned on close), and atomic `.zip` edits.
* **Diff (`Folio.Diff.Core` / `UI`):**
  * **From-Scratch Myers `O(ND)` Diff & Inline Word Highlights:** Common prefix/suffix trimming, forward-trace shortest edit script, **token-level inline word diff highlighting**, **2-Way Interactive Hunk Merge (`← Take` / `Take →`)** with Undo/Redo, **Recursive Folder Diff (`Folders`)** via SHA-256, `Ignore Space` / `Aa` toggles, and hunk navigation.
  * **Text, Code, Word (`.docx`), PDF Comparison & `.patch` Export:** Compare text/code files, paste directly in `Edit` mode, compare **Word `.docx`** paragraphs & tables via `DocumentFormat.OpenXml`, or compare `.pdf` files via `PdfPig` (`--- Page N ---`), and export standard unified `.patch` files.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes (including why `PDFsharp` is pinned to `6.2.4`, the final MIT release before `6.5.0` moved to AGPL-3.0/Commercial).

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu + xvfb-run) & release.yml
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, recents/pins, registries
│   ├── Folio.UI/               # Shared Avalonia chrome, Home menu, themes, SVG icons, Ctrl+K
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
└── tests/                      # 122 automated xUnit tests across 10 test assemblies (29 projects total)
```

## Roadmap

* [x] **M1.0–M1.6** — Modular suite shell, dark/light themes, `Ctrl+K` palette, PDF viewer, page ops, atomic save, `Ctrl+F` search, annotations, 240-DPI true redaction, CI & release workflows
* [x] **Phase 2** — `Folio.Sheets` (formula AST, DAG engine, cycle detection, `.csv`/`.fsheet`, PDF export)
* [x] **Phase 3** — `Folio.Docs` (zero-dependency Markdown AST, split-pane preview, `.md`/`.txt`, A4 PDF export)
* [x] **v2.0 Expansion** — Home tab (`Ctrl+T`), universal printing (`Ctrl+P`), PDF annotations/stamps/split/night-mode/outline/metadata, Sheets multi-sheet & `.xlsx`, Markdown GFM tables/task lists/HTML5, and **Writer** (`.docx`)
* [x] **v2.1 — Photos** — `SkiaSharp`-backed image viewer & non-destructive editor (`.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, histogram, EXIF, presets, crop, resize, folder browsing, format conversion, PDF export)
* [x] **v3.0 — Refinements & Slides** — Unsaved-changes prompts, PDF password/image stamps/batch PNG, Sheets live charts/`VLOOKUP`+`INDEX`+`MATCH`/colors/undoable row-col ops, Writer undo/redo/images/line spacing, Markdown syntax highlighting, Photos compare/crop ratios/EXIF auto-orient, and **Slides (`.pptx`)** with `F5` presenter mode
* [x] **v4.0 — Archive, Diff, Audit & Releases** — Code audit, **Archive** (`.zip`/`.tar`/`.tar.gz`), **Diff** (from-scratch Myers `O(ND)`), Linux `SkiaSharp` ABI & font-locator hardening, live `xvfb-run` Linux smoke-test CI, and self-contained releases (`v4.0.1`)
* [x] **v5.0 — Pro Upgrades Across All 8 Modules** — Diff inline word diff, hunk merge & SHA-256 folder diff; Archive quick-preview, integrity verify & Pack Folder; Sheets cross-sheet formulas, conditional formatting, freeze row & column resize; Markdown interactive checkboxes, local images & dual-theme highlighting; Writer headers/footers & auto-TOC; Slides magnetic snap guides, Z-order & Presenter HUD; Photos Sharpen/Vignette/Auto-Enhance/Censor/Batch; PDF 2-Up, CropBox, AcroForms & Optimizer
* [x] **v6.0 — Native Desktop Menu & Daily-Driver Power Packs (Zero New Packages)** — Clean app naming (`PDF`, `Sheets`, `Writer`, `Slides`, `Markdown`, `Photos`, `Archive`, `Diff`), redesigned native two-pane Home menu with searchable/pinnable recents; PDF E-Signature Studio, interactive Visual Crop, Whiteout, PDF → Word (`.docx`), Bates numbering, Flatten Copy & Batch PDF Pipeline; Writer true inline rich-text runs, Page Setup, OOXML Review Comments & CSV/XLSX Mail Merge; Sheets AutoFilter, Cell Borders & Merge Cells (`.xlsx`), Freeze Columns, live Formula Autocomplete, Data Validation pickers & Pivot/Group-By Summaries; Slides 6 layouts, native `.pptx`/PDF Tables, Element Alignment, Fade transitions, Laser Pointer (`L`) & Pen (`P`); plus `.docx`-vs-`.docx` comparison in Diff — **122/122 passing tests**, **0 warnings**

## Download

Pre-built, self-contained executables (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases) (`folio-win-x64.zip` and `folio-linux-x64.tar.gz`).

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any `.pdf`, `.xlsx`, `.csv`, `.fsheet`, `.docx`, `.pptx`, `.md`, `.txt`, `.png`, `.jpg`, `.webp`, `.bmp`, `.gif`, `.zip`, `.tar`, `.tgz`, `.tar.gz`, `.diff`, or `.patch` path.
