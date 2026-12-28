# Folio

A modular, cross-platform document, book-authoring & design suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF**, **Sheets**, **Writer (`.docx`) + ★ Author Studio (`.fbook` / `.epub` / KDP Print PDF)**, **Slides (`.pptx`)**, **Design (`.fdesign`/`.svg` — Figma + draw.io hybrid)**, **Markdown**, **Photos**, **Archive (`.zip`/`.tar.gz`/`.7z`/`.rar`/`.zst`/`.tzst`/`.fvault`)**, and **Diff (`.diff`/`.patch`/`.docx`/`.pdf`/`.xlsx`/images/hex/3-way)** inside one clean native desktop application for **Windows, macOS (Apple Silicon + Intel), and Linux** with **Side-by-Side Split View (`Ctrl+\` / `⌘\`)**, **Universal Convert & Batch Hub**, **universal printing (`Ctrl+P` / `⌘P`)**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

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

| Archive (`.zip` / `.tar.gz` / `.7z` / `.rar` / `.zst` / `.fvault`) | Diff (Patience + Myers + Inline + Hex + Wipe) |
| :---: | :---: |
| ![Archive](docs/images/archive-dark.png) | ![Diff](docs/images/diff-dark.png) |

## What's Hard Under the Hood (v12.0 — Native macOS Support + Full-Suite Reliability Hardening)

* **True 3-OS Native Distribution & Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Windows, macOS (Apple Silicon & Intel), and Linux Releases:** Ships as a **Windows Inno Setup Installer (`Folio-Setup-x64.exe`)** + **1-file portable `Folio.exe`** (`Folio-Portable-win-x64.zip`, zero loose `.dll` files), **native macOS `.app` inside drag-to-Applications `.dmg` (`Folio-osx-arm64.dmg` & `Folio-osx-x64.dmg`)** with Retina `Folio.icns`, Finder/Dock UTI file associations, native macOS `<NativeMenu>` top bar, `open -R` Reveal in Finder, native `screencapture` + Preview printing, and signed Mach-O binaries, plus a single-file **Linux (`x64`)** bundle (`folio-linux-x64.tar.gz` + `install.sh`).
  * **Crash-Safe Unsaved Recovery & Editable Templates:** Unsaved dirty tabs write real recovery snapshots alongside open file manifests; opening User Templates creates a fresh editable copy instead of overwriting the template; **Side-by-Side Split View (`Ctrl+\` / `⌘\`)**, Tab Power Controls, OS-aware shortcuts (`⌘` on macOS, `Ctrl` on Windows/Linux), Persistent Settings, Universal **Convert & Batch Hub**, Live Jobs Bar, and Fuzzy + MRU `Ctrl+K` / `⌘K`.
* **Design (`Folio.Design.Core` / `UI` — Figma + draw.io Hybrid Studio):**
  * **Infinite Pan/Zoom Vector & Diagram Canvas:** **Rulers & Draggable Ruler Guides** + **Alt-hover distance redlines**, unified 16px dot/line grid with Snap toggle, multi-page CRUD, 14 native primitives with true Bézier `Cloud`, wavy `Document`, `Parallelogram`, `StickyNote` fold, and `Diamond` arrows, **True Vector Pen Tool (`P`)** with Bézier anchor/handle editing & **Skia Boolean Operations (`Union`/`Subtract`/`Intersect`/`Exclude`)**, **Radial Gradients**, **real blurred Drop Shadows on all shapes**, **Frame `ClipContent` clipping**, **Visual Color Tokens / Swatches Manager + Eyedropper (`I`)**, 8-handle resize (including path point scaling), Frame-with-children move, Copy/Cut/Paste/Arrow Nudge/Z-Order/Flip/Align/Distribute, and live multi-select Inspector.
  * **Figma + draw.io Superpowers:** **Reusable Components & Instances (`❖`/`◇`)**, **Pinned Canvas Comment Threads**, **Flex Auto-Layout**, **Draggable Connector Endpoints** + bidirectional `StartArrow`, **Bi-directional Mermaid Import & Export**, searchable **UML/ERD/Device Frame/Cloud Stencils**, **Dev Mode CSS + Tailwind + SVG Snippet Tabs**, and **1×/2×/3×/Transparent/Selection PNG & Transparent SVG Export**.
* **PDF (`Folio.Pdf.Core` / `UI` — Adobe Acrobat Pro Parity):**
  * **Priority-Queued `PDFium` Render Scheduler & Acrobat-Class Studio:** Dedicated worker thread with `PriorityQueue`, 192 MB LRU cache, **Password-Protected PDF Open/Unlock Modal & Post-Save Re-Render**, **Full-Page Organizer Grid**, **Real PDF Compression (`Screen72`/`Ebook150`/`Print300`)**, **100% Offline Pure-C# Skia OCR** (injects invisible selectable text layer), I-Beam Text Selection, Measure Ruler, E-Signature Studio, Visual CropBox, Whiteout, 2-Up Facing Pages, Night Mode, live Header/Footer preview, composite PNG export, and 240-DPI verified Burn-In Redaction.
  * **Standards-Compliant `/Annots`, Compliance, Outlines & Forms:** **Editable `/Annots` Round-Trip + `/IRT` Sticky Note Threads**, **Interactive Canvas AcroForm Placement** (Text, Checkbox, Radio, Dropdown, Signature + nested dotted fields), **Preflight Compliance Inspector Drawer**, **Persistent `/Outlines` Bookmark Editor**, **1-Click PII Auto-Redaction**, **SHA-256 Integrity Seal**, Privacy Sanitize, Bates numbering, PDF → Word (`.docx`), and Batch Pipelines.
* **Sheets (`Folio.Sheets.Core` / `UI` — Microsoft Excel Parity):**
  * **65+ Excel Formula Engine & Full Grid UX:** Hand-written lexer, recursive-descent parser, Kahn incremental DAG, `XLOOKUP`/`SUMIFS`/`COUNTIFS`/`UNIQUE`/`FILTER`, `1000×52` grid with **native horizontal/vertical Scrollbars**, **Auto-Row-Height Wrap Text**, **Per-Edge Cell Borders + Border Color (`.xlsx` round-trip)**, **Sheet Tab Colors**, AutoFill, Flash Fill (`Ctrl+E`), ETL Cleaner, per-sheet AutoFilter, Paste Special (Values/Transpose), Multi-Column Sort, Data Validation, Currency Symbols + `DecimalPlaces`, and cross-sheet PDF export.
  * **Embedded Charts, Data Visualization & Auditing:** **Draggable/Resizable Embedded Floating Charts** (Bar, StackedBar, Line, Area, Scatter, Pie) with **real multi-series OOXML `<c:chart>` `.xlsx` round-trip**, **In-Cell Data Bars, Icon Sets (`▲ ▶ ▼`) & Sparklines (`Line`/`Column`/`WinLoss`)**, Interactive Pivot Table Field Picker, Formula Audit Trace, visible red Note triangles, and Goal Seek.
* **Writer + ★ Author Studio (`Folio.Writer.Core` / `UI` — Complete MS Word Parity + Pro Novel/Non-Fiction Suite):**
  * **Complete Paid MS Word Parity (`Document` Mode, `.docx`):** **True WYSIWYG Active-Block Inline Editing** (live bold/italic/color while typing), **Draggable Ruler First-Line Indent & Tab Stops** wired to Canvas, `.docx`, and PDF, Live **2-Column Canvas Preview**, **Per-Revision Track Changes Review** (`All Markup`/`Final`), **Table Border Presets & Header Shading**, 5 Themes, Global Styles, Smart Typography, Case Conversion, Drop Caps, Callouts, OOXML `EndnotesPart`/`FootnotesPart`, Cross-References, Index, List of Figures, `.docx` Redline Compare, Offline Spell-Checker, Watermarks, Page Borders, Line Numbers, Mail Merge, and Document Protection.
  * **Pro `★ Author Studio` Mode Toggle (`.fbook` — Scrivener + Plottr + Campfire + ProWritingAid + Atticus Unified):** Full **`CommandHistory` Undo/Redo (`Ctrl+Z`/`Ctrl+Y`)** across structural & editorial edits + 6 dedicated workspaces: **Draft** (Binder, live Inline Formatting Toolbar compiled to EPUB 3.0 & Print PDF, Scrivenings, Side-by-Side Snapshot Diff, Focus Themes, Zen, Goals, Pomodoro, Research links), **Corkboard** (inline card editing), **Plot Grid** (2D Swimlane Matrix + 4 beat templates + Timeline Conflict Detector), **Story Bible** (Character × Scene Matrix + Relationship Web), **Prose Edit** (offline analyzer with exact span jump + Pacing Chart), and **Compile Studio** (granular typography + Live Typeset Preview → **EPUB 3.0**, **KDP Print PDF**, **Shunn `.docx`**).
* **Slides (`Folio.Slides.Core` / `UI` — PowerPoint / Keynote Parity):**
  * **Rich Text, OOXML Charts, Dual-Monitor Console & Morph:** **Rich Inline Text Runs** (`**bold**`, `*italic*`, `__underline__`, `[#HEX]color[/]`, hyperlinks, bullets — Canvas, PDF & `.pptx` round-trip), **Real OOXML `<c:chart>` (`ChartPart`) & Multi-Type/Multi-Series Charts** (Bar, StackedBar, Line, Pie, Donut), **True Dual-Monitor Presenter Console (`Shift+F5`)** synced with fullscreen slide display, **Slide Sorter Grid**, 60fps `SlideMorphInterpolator` playback + Rehearsal Timings, `<a:schemeClr>` theme color resolution, Slide Comments, SmartArt, Slide Master, 1920×1080 PNG Export, and 4-per-page PDF Handouts.
* **Markdown (`Folio.Docs.Core` / `UI` — Obsidian + Typora Parity):**
  * **Recursive AST, Transclusion & Live Syntax Highlighting:** **Recursive Inline AST** (`**bold *italic* and \`code\`**`), inline images, cycle-guarded **`![[Note]]` / `![[Note#Heading]]` Vault Transclusion**, **Interactive Collapsible Callouts (`> [!NOTE]-` / `<details>`)**, **GFM Table Column Alignment** (Preview, HTML, DOCX & PDF), **Live Editor Syntax Highlighting**, LaTeX Math & Mermaid Flowchart previews, `#tags` Explorer, Create/Delete/Daily Note, smart list continuation, and interactive **Pan/Zoom/Drag Vault Knowledge Graph**.
* **Photos (`Folio.Photos.Core` / `UI` — Lightroom + Snagit Parity):**
  * **Non-Destructive Lightroom Pipeline & Snagit Markup:** **Visual Interactive 5-Point Spline Tone Curve Control** overlaid on live luminance histogram, **True Non-Destructive Crop + Uncrop**, **Vibrance / Whites / Blacks / Noise Reduction / Film Grain**, **Spot Healing & Local Radial Masks** (feathered EV/Sat/Warmth + Invert), **Thumbnail Filmstrip & Star Ratings (`★1..5` + filter + `.folio-ratings.json`)**, 8-Channel Full H/S/L Color Mixer, Split Toning, Clarity, Levels, Save/Load `.fpreset`, EXIF Strip toggle, Clipboard Copy/Paste, 3s/5s Delayed Screen Capture, full Markup Layer, and PDF Contact Sheets.
* **Archive (`Folio.Archive.Core` / `UI` — 7-Zip / WinRAR Pro Parity):**
  * **Pure-C# Encrypted ZIP, Streaming Vault & Extended Formats:** **Standard Password-Protected ZIP** (pure-C# WinZip AES-256 AE-2 + PKWARE ZipCrypto read/write + inline Unlock), **Streaming `.fvault` v2 Chunked AES-256-GCM**, **Folder Tree Sidebar & Flat View**, **16-Byte Hex Binary Preview**, **`.7z` / `.rar` / `.zst` support** alongside `.zip`/`.tar`/`.tar.gz`/`.gz`, O(N) `.tar.gz` dedup/extract, recursive folder drag-drop, Extract Conflict Policy, Content Grep, 1-Click Dedup ZIP, and Edit-in-Place Auto-Repack.
* **Diff (`Folio.Diff.Core` / `UI` — Beyond Compare Pro Parity):**
  * **Patience/Histogram, Inline Editing, Hex Grid & Slider Wipe:** **Patience/Histogram Diff Engine** (auto-fallback on >2,000 edits + Algorithm selector), **Inline Editable Side-by-Side Panes (`✎ Inline` + Undo/Redo + `Save L`/`Save R`)**, **Fixed-Offset 16-Byte Full Binary Hex Grid** (`Diffs only`, `0x` jump, Prev/Next Diff), **Image Diff Interactive Slider-Wipe Overlay & Live ΔRGB Tolerance (`0..64`)**, Clickable Diff Minimap, Unified syntax + inline highlights + collapse dividers, Interactive 3-Way Conflict Resolver, Folder Diff Batch Sync, Spreadsheet Cell/Formula Diff, HTML5, `.patch`, and PDF Redline Reports.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IUserSettingsService`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes.

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu + macOS-14) & release.yml (4 targets)
├── installer/                  # FolioSetup.iss, linux-install.sh & macos/ (.app/.dmg + Info.plist)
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
└── tests/                      # 240 automated xUnit tests across 11 test assemblies (31 projects total)
```

## Download

Pre-built, self-contained releases (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases):
* **Windows Installer (Recommended):** `Folio-Setup-x64.exe` — installs Folio with Start Menu shortcut & file associations.
* **Windows Portable (Single File):** `Folio-Portable-win-x64.zip` — contains **only `Folio.exe`** (zero loose DLLs!).
* **macOS Apple Silicon (M1–M4):** `Folio-osx-arm64.dmg` — native `Folio.app` drag-to-Applications disk image.
* **macOS Intel (`x64`):** `Folio-osx-x64.dmg` — native `Folio.app` drag-to-Applications disk image.
* **Linux (`x64`):** `folio-linux-x64.tar.gz` — single-file `Folio` binary + `install.sh` desktop launcher.

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --convert --sample-book --sample-design --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any supported file path (`.pdf`, `.xlsx`, `.docx`, `.fbook`, `.pptx`, `.fdesign`, `.md`, `.png`, `.zip`, `.7z`, `.rar`, `.zst`, `.fvault`, `.diff`, etc.).
