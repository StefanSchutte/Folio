# Folio

A modular, cross-platform document suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF**, **Sheets**, **Writer (`.docx`)**, **Slides (`.pptx`)**, **Markdown**, **Photos**, **Archive (`.zip`/`.tar.gz`)**, and **Diff (`.diff`/`.patch`/`.docx`/`.pdf`/`.xlsx`/images/3-way)** inside one extensible, multi-tab desktop shell with **Side-by-Side Split View (`Ctrl+\`)**, **Universal Convert & Batch Hub**, **universal printing (`Ctrl+P`)**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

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

| Archive (`.zip` / `.tar.gz`) | Diff (Myers + 3-Way + Visual) |
| :---: | :---: |
| ![Archive](docs/images/archive-dark.png) | ![Diff](docs/images/diff-dark.png) |

## What's Hard Under the Hood (v7.0 — Paid-Suite Parity & Beyond)

* **Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Side-by-Side Split View (`Ctrl+\`), Tab Power Controls & Persistent Settings (`Ctrl+,`):** View and edit any two open documents side-by-side with a draggable `GridSplitter` and pane swap; right-click tabs to **Pin**, **Split Right**, **Close Others / Right**, **Copy Path**, or **Reveal in Explorer**; switch tabs with `Ctrl+Tab` / `Ctrl+1..9` and reopen closed tabs with `Ctrl+Shift+T`. Preferences (theme, session restore, recovery interval, Command Palette MRU) persist locally in JSON.
  * **Universal Convert & Batch Hub + Live Jobs Bar:** Dedicated **Convert & Batch** Home section powered by `IConversionRegistry` exposing every offline cross-suite pipeline (`.docx ↔ .md`, `.docx/.xlsx/.pptx/.md/images → .pdf`, `.pdf → .docx`) for single files or entire folders, with live status-bar progress and `Cancel`.
  * **Fuzzy `Ctrl+K` Command Palette, Crash Recovery, External-Change Watch & User Templates:** Subsequence fuzzy scoring (`"epdf"` → `"Export to PDF"`) with MRU ranking, background recovery manifests, disk-change reload banners, `Save Active Document as Template`, universal printing (`Ctrl+P`), drag-and-drop, and unsaved-changes protection.
* **PDF (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued, Thread-Safe Render Scheduler:** Serializes `PDFium` rasterization onto a dedicated worker thread using a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded LRU bitmap cache (192 MB default, live hit-rate telemetry).
  * **Interactive Acrobat-Class Studio:** Interactive **I-Beam Text Selection** (`Copy` / `Highlight` / `Redact` floating bar), **Measure Ruler (`mm · in · pt`)**, 4-corner annotation resize handles, double-click text edit, custom highlight colors & stroke widths, `Pages | Outline | Notes` sidebar, **E-Signature Studio** (with saved signature delete), visual **CropBox** masking, **Whiteout**, **2-Up Facing Pages**, and Night Reading Mode.
  * **Legal & Privacy Power Tools:** **Regex (`.*`) Search + One-Click "Redact All"**, **Privacy Sanitize Copy** (strips metadata & comments, burns redactions at 240 DPI — verified zero-leak via `PdfPig`), Insert Blank / Duplicate / Reverse / Split-Every-N-Pages, Watermark angle/size, Bates numbering (`Start`/`Digits`) with live footer preview, custom Headers & Footers (`{page}`/`{pages}`/`{date}`/`{title}`), undoable **AcroForm** edits, **PDF → Editable Word (`.docx`)**, Flatten Copy, Optimizer, and Batch PDF Pipelines.
* **Sheets (`Folio.Sheets.Core` / `UI`):**
  * **65+ Excel-Compatible Formula Engine & Incremental DAG:** Hand-written lexer, recursive-descent parser (cross-sheet refs like `'Q1 Budget'!B2:B6`), immutable `record` AST, `FormulaCatalog` live autocomplete, Kahn's algorithm DAG recalculation with `#CYCLE!` recovery, and 65+ functions including `XLOOKUP`, `SUMIFS`, `COUNTIFS`, `AVERAGEIFS`, `IFS`, `SWITCH`, `STDEV`, `VAR`, `RANK`, `PERCENTILE`, `YEAR`/`MONTH`/`DAY`/`EOMONTH`/`DATEDIF`, `TEXT`, `VALUE`, `REPT`, `TEXTJOIN`, `UNIQUE`, and `FILTER`.
  * **Excel Power Features & ETL Tools:** `1000×52` dynamic grid, drag-to-**AutoFill** corner handle, **Flash Fill (`Ctrl+E`)**, **Remove Duplicates**, **Text-to-Columns**, **ETL Data Cleaner**, row-collapsing **AutoFilter**, Freeze Rows & Columns, AutoFit column double-click, row resizing, multi-cell Cut/Copy/Paste/Delete, `Ctrl+B/I/U`, `Ctrl+H` Find & Replace, custom conditional rule builder, 5-aggregation **Pivot Summaries**, Data Validation dropdowns, Cell Borders & Merge Cells (`.xlsx`), Sheet Rename/Duplicate/Move/Delete, collapsible Live Charts (`Bar`/`Line`/`Pie`), and styled multi-strip PDF export.
* **Writer (`Folio.Writer.Core` / `UI`):**
  * **Full Word-Class Authoring & OOXML Round-Trip:** True inline rich-text runs (`WriterInlineRun` + `RichRunTextBlock`), 5-color Highlight, Superscript/Subscript, `Justify`, 3-level nested lists/indents, custom paragraph spacing, Page Breaks, Page Setup (`A4`/`Letter`/`Legal`, orientation, margins), OOXML `<w:hyperlink>`, **OOXML Track Changes (`<w:ins>`/`<w:del>` + Accept/Reject)**, anchored OOXML **Review Comments**, `FootnotesPart` footnotes, aspect-preserving embedded images + captions, styled tables (`+Row`/`-Row`/`+Col`/`-Col`), running headers/footers with `"Page X of Y"`, and one-click Auto-TOC.
  * **Productivity & Cross-Suite Superpowers:** Format Painter, Clear Formatting, `Ctrl+H` Find & Replace, collapsible Left Outline sidebar, Zoom (`75–200%`), full Undo/Redo, **Offline CSV/XLSX Mail Merge**, and bidirectional **`.docx → .md`** conversion (`WriterToMarkdownConverter`).
* **Slides (`Folio.Slides.Core` / `UI`):**
  * **Design Studio & 1-Click `MD → Deck`:** 6 slide layouts, inline-editable native **Tables** (`<a:tbl>`), Shapes (`Rectangle`, `Ellipse`, `Line`, `Arrow`, `Triangle`, `Callout`), native **Bar Charts** with data editor, 8-point resize + rotation handles, Shift+Click multi-select + Align/Distribute, magnetic snap guides, `Ctrl+C/V/D` + arrow nudging, Opacity/CornerRadius/StrokeColor/FontFamily/Underline, per-slide backgrounds, Slide Numbers & Footer, `Ctrl+F` Find & Replace, and **1-Click `MarkdownToSlidesImporter` (`MD→Deck`)**.
  * **Fullscreen Presenter Mode (`F5`):** Real `Fade`/`Slide`/`Zoom` `<p:transition>` effects, click-to-reveal `AnimationOrder`, `B`/`W` blackout/whiteout, numeric slide jump, live Laser Pointer (`L`), Annotation Pen (`P`), and Next-Slide preview inside the Speaker Notes HUD (`N`).
* **Markdown (`Folio.Docs.Core` / `UI`):**
  * **Obsidian/Typora-Class GFM Engine:** Zero-dependency AST supporting **YAML Frontmatter cards**, GitHub/Obsidian **Callouts** (`[!NOTE]`/`[!TIP]`/`[!IMPORTANT]`/`[!WARNING]`/`[!CAUTION]`), Footnotes (`[^1]`), **`[[wikilinks]]`**, `***bold-italic***`, nested lists, GFM tables, clickable task checkboxes, fenced code highlighting (Dark & Light), and drag-drop local image insertion.
  * **Workspace & Export:** `Editor | Split | Preview` with draggable `GridSplitter` & synced scroll, Line Numbers gutter, Focus Mode, `Outline | Vault` folder explorer sidebar, Regex/MatchCase/WholeWord Find & Replace, clickable Preview links & wikilinks, rich inline-formatted PDF export with embedded images, standalone HTML5, and **`.md → .docx`** (`DocToDocxConverter`).
* **Photos (`Folio.Photos.Core` / `UI`):**
  * **Lightroom-Style Non-Destructive Pipeline:** `Exposure`, `Highlights`, `Shadows`, `Tint`, 3-point `Levels` (`Black`/`Gamma`/`White` via Skia LUT), `Straighten (-45°..+45°)` with auto-zoom corner crop, draggable 8-handle Crop (`Free`/`1:1`/`3:2`/`4:3`/`16:9`), Privacy Censor mosaic, Before/After split slider, Auto-Enhance, Sharpen, Vignette, 6 presets, live RGB+Luma histogram, and zero-dependency JPEG EXIF reader.
  * **Screenshot Markup, Filmstrip & Contact Sheets:** Non-destructive **Markup Layer** (`Arrow`, `Rectangle`, `StepBadge ①②③`, `Text`, `Watermark`), Export Quality slider (`10–100%`) with live JPEG size estimate & EXIF strip toggle, Folder Filmstrip, **Multi-Photo PDF Contact Sheet**, and upgraded Batch Pipeline.
* **Archive (`Folio.Archive.Core` / `UI`):**
  * **Full 7-Zip/WinRAR Workflow:** Multi-select Extract & Delete, clickable column sorting (`Name`/`Type`/`Size`/`Packed`/`Modified`), drag-drop files into `.zip`, New Folder, Rename, New Blank `.zip`, Compression Level selector (`Optimal`/`Smallest`/`Fastest`/`Store`), per-entry **SHA-256 & CRC32** checksum inspector, **`.zip` ↔ `.tar` ↔ `.tar.gz`** format conversion, Quick-Preview pane, Zip-Slip path-traversal guard, and **Transparent Edit-in-Place & Auto-Repack** (`FileSystemWatcher` automatically repacks edits saved from any Folio tab back into the source `.zip`).
* **Diff (`Folio.Diff.Core` / `UI`):**
  * **Beyond Compare Parity + Visual & Office Diff:** From-scratch Myers `O(ND)` diff with inline word highlights, inline per-hunk `→`/`←` merge arrows with Undo/Redo, **3-Way Merge Studio** (`Base`/`Left`/`Right` auto-merge + conflict markers), **Visual Image Diff Heatmap** (`SkiaSharp` red pixel-delta heatmap + exact changed pixel % count), **Spreadsheet Cell & Formula Diff** (`.xlsx`/`.csv`), `.docx`/`.pdf`/archive manifest diff, Recursive SHA-256 Folder Diff with **`Sync L→R` / `R→L`** & `Diffs only` filter, Collapse Unchanged (`±3` context), `Ctrl+F` Find, `F7`/`F8`, `.patch` export, and **PDF Redline Report** export.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IUserSettingsService`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes (including why `PDFsharp` is pinned to `6.2.4`, the final MIT release before `6.5.0` moved to AGPL-3.0/Commercial).

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu + xvfb-run) & release.yml
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, settings, recents, registries
│   ├── Folio.UI/               # Shared Avalonia chrome, Split View, Convert Hub, themes, Fuzzy Ctrl+K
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
└── tests/                      # 145 automated xUnit tests across 10 test assemblies (29 projects total)
```

## Roadmap

* [x] **M1.0–M1.6** — Modular suite shell, dark/light themes, `Ctrl+K` palette, PDF viewer, page ops, atomic save, `Ctrl+F` search, annotations, 240-DPI true redaction, CI & release workflows
* [x] **Phase 2–3** — `Folio.Sheets` (formula AST, DAG engine, cycle detection, `.csv`/`.fsheet`) & `Folio.Docs` (zero-dependency Markdown AST, split-pane preview)
* [x] **v2.0–v3.0** — Home tab (`Ctrl+T`), universal printing (`Ctrl+P`), **Writer** (`.docx`), **Photos**, **Slides** (`.pptx`) with `F5` presenter mode, unsaved-changes prompts
* [x] **v4.0–v5.0** — **Archive** (`.zip`/`.tar`/`.tar.gz`), **Diff** (Myers `O(ND)`), Linux `SkiaSharp` ABI & font-locator hardening, `xvfb-run` Linux CI, Pro upgrades across all 8 modules
* [x] **v6.0** — Native desktop Home menu, clean app naming, PDF E-Sign/Crop/Whiteout/PDF→Word/Bates/Batch, Writer inline runs/Comments/Mail Merge, Sheets AutoFilter/Borders/Merge/Validation/Pivot, Slides 6 layouts/Tables/Laser/Pen, Diff `.docx` comparison
* [x] **v7.0 — Paid-Suite Parity & Beyond (Zero New Packages)** — Complete 9-phase upgrade across all 8 modules + Suite Shell: Side-by-Side Split View (`Ctrl+\`), Persistent Settings (`Ctrl+,`), Universal Convert & Batch Hub, Fuzzy/MRU `Ctrl+K`, Tab Pinning/Reopen/Context Menu, User Templates, Crash Recovery; Writer OOXML Track Changes, Footnotes, Hyperlinks, Outline & `.docx → .md`; Sheets 65+ formulas (`XLOOKUP`/`SUMIFS`/`UNIQUE`/`FILTER`), Drag-AutoFill, Flash Fill (`Ctrl+E`), ETL Cleaner; PDF I-Beam Text Select, Measure Ruler, Regex "Redact All", Privacy Sanitize Copy, Notes tab & Custom Headers/Footers; Slides Native Charts, Rotation, Multi-Select, `MD → Deck` & Reveal Animations; Markdown YAML Frontmatter, Callouts, Footnotes, `[[wikilinks]]`, Vault Explorer & `.md → .docx`; Photos Exposure/Highlights/Shadows/Levels LUT, Straighten, Screenshot Markup, Filmstrip & PDF Contact Sheet; Archive Multi-Select, Sort, Drag-Drop Add, SHA-256/CRC32, Format Convert & Edit-in-Place Auto-Repack; Diff 3-Way Merge Studio, Visual Image Diff Heatmap, Spreadsheet Cell/Formula Diff, Folder Sync & PDF Redline Report — **145/145 passing tests**, **0 warnings**

## Download

Pre-built, self-contained executables (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases) (`folio-win-x64.zip` and `folio-linux-x64.tar.gz`).

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --convert --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any supported file path.
