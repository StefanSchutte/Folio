# Folio

A modular, cross-platform document, book-authoring & design suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF**, **Sheets**, **Writer (`.docx`) + ★ Author Studio (`.fbook` / `.epub` / KDP Print PDF)**, **Slides (`.pptx`)**, **Design (`.fdesign`/`.svg` — Figma + draw.io hybrid)**, **Markdown**, **Photos**, **Archive (`.zip`/`.tar.gz`/`.fvault`)**, and **Diff (`.diff`/`.patch`/`.docx`/`.pdf`/`.xlsx`/images/hex/3-way)** inside one clean **single-file desktop application (`Folio.exe` + Windows Installer)** with **Side-by-Side Split View (`Ctrl+\`)**, **Universal Convert & Batch Hub**, **universal printing (`Ctrl+P`)**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Home](docs/images/welcome.png)

## Screenshots

| ★ Author Studio — Drafting Sanctuary (`.fbook`) | ★ Author Studio — Story Bible & Relationship Web |
| :---: | :---: |
| ![Author Studio Draft](docs/images/author-studio-draft.png) | ![Author Studio Story Bible](docs/images/author-studio-bible.png) |

| ★ Author Studio — Prose Diagnostics & Pacing | Writer — MS Word Document Mode (`.docx`) |
| :---: | :---: |
| ![Author Studio Prose](docs/images/author-studio-prose.png) | ![Writer](docs/images/writer-dark.png) |

| Design (Figma + draw.io Studio) | PDF |
| :---: | :---: |
| ![Design](docs/images/design-dark.png) | ![PDF](docs/images/pdf-editor-dark.png) |

| Sheets | Slides (`.pptx`) |
| :---: | :---: |
| ![Sheets](docs/images/sheets-dark.png) | ![Slides](docs/images/slides-dark.png) |

| Markdown | Photos |
| :---: | :---: |
| ![Markdown](docs/images/docs-dark.png) | ![Photos](docs/images/photos-dark.png) |

| Archive (`.zip` / `.tar.gz` / `.fvault`) | Diff (Syntax + Myers + 3-Way + Visual + Hex) |
| :---: | :---: |
| ![Archive](docs/images/archive-dark.png) | ![Diff](docs/images/diff-dark.png) |

## What's Hard Under the Hood (v10.0 — Deep Paid-Software Parity Across All 9 Modules)

* **Zero-Clutter Distribution & Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Single-File Binary + Real Windows Installer:** Ships as a **Windows Inno Setup Installer (`Folio-Setup-x64.exe`)** with Start Menu shortcuts and file associations, a **1-file portable `Folio.exe`** (`Folio-Portable-win-x64.zip` — zero loose `.dll` files, self-extracting native `SkiaSharp` + `PDFium`), and a single-file Linux bundle (`folio-linux-x64.tar.gz` + `install.sh`).
  * **Side-by-Side Split View (`Ctrl+\`), Tab Power Controls & Persistent Settings (`Ctrl+,`):** Split any two open documents with a draggable `GridSplitter` and pane swap; right-click tabs to **Pin**, **Split Right**, **Close Others / Right**, **Copy Path**, or **Reveal in Explorer**; `Ctrl+Tab` / `Ctrl+1..9` / `Ctrl+Shift+T`.
  * **Universal Convert & Batch Hub + Live Jobs Bar + Fuzzy `Ctrl+K`:** Dedicated **Convert & Batch** section (`IConversionRegistry`) for offline cross-suite pipelines (single file or folder batch), subsequence Fuzzy + MRU `Ctrl+K`, Crash Recovery, External-Change Watch, User Templates, and universal `Ctrl+P` printing.
* **Design (`Folio.Design.Core` / `UI` — Figma + draw.io Hybrid Studio):**
  * **Infinite Pan/Zoom Vector & Diagram Canvas:** Unified 16px dot/line grid with Snap toggle, multi-page CRUD (Rename/Duplicate/Delete + Canvas BG), 14 native primitives with true Bézier `Cloud`, wavy `Document`, `Parallelogram`, `StickyNote` fold, and `Diamond` arrows, 8-handle resize (including path point scaling), Frame-with-children move, magnetic snap guides, Copy/Cut/Paste/SelectAll/Arrow Nudge, Z-Order `[`/`]`, Flip H/V, Align Bottom, equal-gap Distribute H/V, Zoom-to-Selection (`Shift+2`), and live multi-select Inspector (Font Family, Italic, Text Color, Gradient Angle).
  * **Figma + draw.io Superpowers:** **Reusable Components & Instances (`❖`/`◇` Make/Insert/Sync)**, **Pinned Canvas Comment Threads**, **Flex Auto-Layout** with `LayoutAlign`, **Draggable Connector Endpoints** + bidirectional `StartArrow`, **Bi-directional Mermaid Import & Export** (subgraphs + chained edges), searchable **UML/ERD/Device Frame/Cloud Stencils**, **Dev Mode CSS + Tailwind + SVG Snippet Tabs**, and **1×/2×/3×/Transparent/Selection PNG & Transparent SVG Export**.
* **PDF (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued `PDFium` Render Scheduler & Acrobat-Class Studio:** Dedicated worker thread with `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`), 192 MB LRU cache, I-Beam Text Selection, Measure Ruler (`mm · in · pt`), E-Signature Studio, Visual CropBox, Whiteout, 2-Up Facing Pages, Night Mode, live Header/Footer canvas preview, composite PNG export (annotations + redactions + CropBox), single-Undo batch redaction/highlight, and 240-DPI verified Burn-In Redaction.
  * **Compliance, Outlines & Forms Suite:** **Dedicated Preflight Compliance Inspector Drawer**, **Persistent `/Outlines` Bookmark Editor (Add/Delete/Jump)**, **1-Click PII Auto-Redaction Presets**, **Interactive AcroForm Field Creator** (preserving encryption on save), **SHA-256 Integrity Seal Certificate Export**, Privacy Sanitize Copy, Bates numbering, PDF → Word (`.docx`), and Batch Pipelines.
* **Sheets (`Folio.Sheets.Core` / `UI`):**
  * **65+ Excel-Compatible Formula Engine & Incremental DAG:** Hand-written lexer, recursive-descent parser, live Named Range expansion in `SetCell`, `#REF!` formula updates on deleted rows/cols, cross-sheet Undo recalc, Kahn DAG recalc, `XLOOKUP`, `SUMIFS`, `COUNTIFS`, `AVERAGEIFS`, `UNIQUE`, `FILTER`, `1000×52` grid, drag-AutoFill, Flash Fill (`Ctrl+E`), ETL Cleaner, per-sheet AutoFilter isolation, Formula-Preserving Copy/Paste + **Paste Special (Values / Transpose)**, **Multi-Column Sort**, **Enforced Data Validation**, Currency Symbol Picker (`$`/`€`/`£`/`¥`) + `DecimalPlaces` `.xlsx` round-trip, and cross-sheet PDF export.
  * **Modeling, Pivot & Auditing:** **Interactive Pivot Table Field Picker**, **Formula Audit Trace Banner**, **Visible Red Cell Note Triangles** (persisted in `.xlsx`/`.fsheet`/Duplicate), **Goal Seek** + **Format as Table** with full Undo/Redo.
* **Writer + ★ Author Studio (`Folio.Writer.Core` / `UI` — Complete MS Word Parity + Pro Novel/Non-Fiction Suite):**
  * **Complete Paid MS Word Parity (`Document` Mode, `.docx`):** Live **2-Column Canvas Preview**, **Per-Revision Track Changes Review** (Next Change / Accept This / Reject This / `All Markup` vs `Final`), **Table Border Presets & Header Shading**, 5 Document Themes, Global Style Sheet, interactive Horizontal Margin Ruler, Smart Typography, Case Conversion, Drop Caps, Callout Cards, Symbol Picker, OOXML `EndnotesPart` & `FootnotesPart`, Cross-References, Alphabetical Index, List of Figures, `.docx` Redline Compare, Offline Spell-Checker, Paper Tints, Live Watermarks, Page Borders, Line Numbers, Mail Merge, and Review-Lock Protection.
  * **Pro `★ Author Studio` Mode Toggle (`.fbook` — Scrivener + Plottr + Campfire + ProWritingAid + Atticus Unified):** 6 dedicated workspaces: **Draft** (Scrivener Binder, live **Inline Formatting Toolbar** `B`/`I`/`U`/`Quote`/`H2` compiled directly to styled EPUB 3.0 & Print PDF, continuous Scrivenings, **Side-by-Side Snapshot Diff Compare**, Trash/Restore, 4 Focus Themes, Zen Focus, Daily Goals, Pomodoro Sprint Timer, Research Binder links), **Corkboard** (inline Title & Synopsis editing on index cards), **Plot Grid** (**2D Plotlines × Chapters Swimlane Matrix** + inline beat editing + 4 templates + Timeline Conflict Detector), **Story Bible** (5 entity kinds + **Character × Scene Appearance Matrix** + interactive Relationship Web), **Prose Edit** (offline ProWritingAid/Hemingway engine with **exact character-offset span jump** + Pacing Chart), and **Compile Studio** (granular Body Font / Size / Line Spacing / Gutter / First-Line Indent + **Live Typeset Book Page Preview** → validated **EPUB 3.0**, **KDP Print PDF**, & **Shunn `.docx`**).
* **Slides (`Folio.Slides.Core` / `UI`):**
  * **Design Studio, 60fps Morph & Handouts:** 6 layouts, native `<a:tbl>` tables, shapes, positive & negative **Bar Charts**, 8-handle resize + rotation, **Multi-Select Group Drag**, **SmartArt Presets**, **Slide Master**, external PowerPoint **`<a:schemeClr>` theme color resolution**, **Slide Comments Review Panel**, **1920×1080 High-DPI PNG Export**, **PDF Handouts (4-per-page with notes lines)**, and `F5` Fullscreen Presenter with **live 60fps `SlideMorphInterpolator` playback** + **Rehearsal Timing Capture**, Laser (`L`), Pen (`P`), and `B`/`W`.
* **Markdown (`Folio.Docs.Core` / `UI`):**
  * **Obsidian/Typora-Class Workspace:** Debounced preview + image cache + typing undo coalescing, **LaTeX Math (`$...$` / `$$...$$`)** & **Mermaid Flowchart visual previews**, `==highlight==`/`^sup^`/`~sub~`, Copy Code buttons, smart `Enter` list continuation & `Tab` indent, YAML Frontmatter, Callouts, Footnotes, `[[wikilinks]]`, GFM tables, interactive checkboxes, indented hierarchical TOC, editable Word Goal, **`#tags` Explorer + Create/Delete/Daily Note**, Backlinks, interactive **Pan/Zoom/Drag Vault Knowledge Graph**, and HTML5 / PDF / `.docx` export.
* **Photos (`Folio.Photos.Core` / `UI`):**
  * **Lightroom + Snagit Studio:** Off-UI-thread debounced preview, Exposure/Highlights/Shadows/Tint, 3-point Levels LUT, 5-Point Tone Curve, Clarity, Split Toning, **8-Channel Full H/S/L Color Mixer (Hue + Sat + Lum)**, Straighten, **8-Handle Aspect-Locked Crop**, Privacy Censor, Before/After Compare, **Markup Layer (rendered cleanly after color grading: `Arrow`, `Rect`, `Ellipse`, `Highlighter`, `BlurBox`, `Step ①②③`, `Text`, `Watermark`, Stroke Width, Click-to-Select & Delete)**, **Instant & 3s/5s Delayed Screen Capture**, **Clipboard Copy/Paste (`Ctrl+C`/`Ctrl+V`)**, **Save & Load `.fpreset` Recipes**, working **Strip EXIF Toggle**, Folder Filmstrip, and PDF Contact Sheets.
* **Archive (`Folio.Archive.Core` / `UI`):**
  * **Full 7-Zip/WinRAR + Encrypted Vault:** `.zip`, `.tar`, `.tar.gz`, plain **`.gz`**, and **`.fvault`** support; single-pass O(N) `.tar.gz` duplicate scan & batch extract; recursive folder drag-drop; **Extract Conflict Policy (`Overwrite`/`Skip`/`AutoSubfolder`)**; **Convert → `.zip` / `.tar` / `.tar.gz`**; **Archive Content Grep**; **1-Click Dedup ZIP**; configurable Split Chunk MB UI; Edit-in-Place Auto-Repack; AES-256-GCM `.fvault`; ZIP Comments; and keyboard navigation (`Backspace`/`Enter`/`Delete`).
* **Diff (`Folio.Diff.Core` / `UI`):**
  * **Beyond Compare Parity + Minimap & 3-Way Resolver:** Myers `O(ND)` diff with inline word highlights + live Syntax Highlighting in **both Split & Unified views**, **Clickable Diff Overview Minimap**, `··· N unchanged lines hidden ···` collapse dividers, **Show Whitespace (`·`/`→`)**, per-hunk & **Merge All `L→R`/`R→L`**, **Interactive 3-Way Conflict Resolver** (`Accept Left / Right / Both`), **Folder Diff Batch Sync (`Mirror L→R` / `Update Newer` / Exclusion Globs)**, Visual Image Heatmap, Spreadsheet Cell/Formula Diff, Binary Hex Diff, Ignore Regex Rules, HTML5, `.patch`, and PDF Redline Reports.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IUserSettingsService`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes.

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu single-file xvfb-run) & release.yml
├── installer/                  # FolioSetup.iss (Inno Setup 6) + linux-install.sh
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, settings, recents, registries
│   ├── Folio.UI/               # Shared Avalonia chrome, Split View, Convert Hub, themes, Fuzzy Ctrl+K
│   ├── Folio.Desktop/          # Single-file Folio.exe entry point, DI root, MainWindow, PrintService
│   └── Modules/
│       ├── Pdf/                # Folio.Pdf.Core + Folio.Pdf.UI
│       ├── Sheets/             # Folio.Sheets.Core + Folio.Sheets.UI
│       ├── Writer/             # Folio.Writer.Core + Folio.Writer.UI (MS Word + ★ Author Studio)
│       ├── Slides/             # Folio.Slides.Core + Folio.Slides.UI
│       ├── Design/             # Folio.Design.Core + Folio.Design.UI (Figma + draw.io studio)
│       ├── Docs/               # Folio.Docs.Core + Folio.Docs.UI
│       ├── Photos/             # Folio.Photos.Core + Folio.Photos.UI
│       ├── Archive/            # Folio.Archive.Core + Folio.Archive.UI
│       └── Diff/               # Folio.Diff.Core + Folio.Diff.UI
└── tests/                      # 185 automated xUnit tests across 11 test assemblies (31 projects total)
```

## Download

Pre-built, self-contained releases (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases):
* **Windows Installer (Recommended):** `Folio-Setup-x64.exe` — installs Folio with Start Menu shortcut & file associations.
* **Windows Portable (Single File):** `Folio-Portable-win-x64.zip` — contains **only `Folio.exe`** (zero loose DLLs!).
* **Linux (`x64`):** `folio-linux-x64.tar.gz` — single-file `Folio` binary + `install.sh` desktop launcher.

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --convert --sample-book --sample-design --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any supported file path (`.pdf`, `.xlsx`, `.docx`, `.fbook`, `.pptx`, `.fdesign`, `.md`, `.png`, `.zip`, `.fvault`, `.diff`, etc.).
