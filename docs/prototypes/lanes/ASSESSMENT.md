# Lanes view for the page canvas -- prototype assessment

Branch `lanes-prototype`, based on `collapse-documents`. Written 2026-12-01. Nothing here is meant to
ship as it stands.

## Recommendation

**Finish it, in two stages with a stop in between.** The view does what was asked for: at 200 pages the
grid shows less than one document per screen and the lanes show three with their headings, and every
interaction the grid has was brought across. The cost is permanent -- a second canvas means everything
comctl32 gave for free now has to be kept in step by hand.

**Stage 1, accessibility and tests, is done except for the two things only a person can do** (see
"Stage 1" below): listening to it with Narrator, and looking at it in a Windows contrast theme. That is
the stop: if the Narrator session is not acceptable, leave it here and the grid has lost nothing.
Stage 2 is the remaining polish.

Estimate for what is left: **about 2 weeks** of one person after the Narrator session, medium risk.
The risk is not in any single item; it is in the two views drifting apart afterwards.

## What the prototype is

- `NAPS2.Lib/EtoForms/Widgets/LaneLayout.cs` -- where everything is and what a point means: lanes,
  cells, hit testing, the drop position, the neighbour for Up and Down, scrolling. No WinForms in it.
- `NAPS2.Lib.WinForms/EtoForms/WinForms/WinFormsLanesView.cs` -- the second `IListView<T>`: a drawn
  `Control` with one vertical scroll bar, drawing and input.
- `NAPS2.Lib.WinForms/EtoForms/WinForms/LanesAutomation.cs` -- what a screen reader sees: a UI
  Automation provider for the canvas.
- A toggle beside the page-number button (`DesktopForm.GetLanesButton`, `ToggleLanes`), stored as
  `ShowDocumentLanes` in `CommonConfig`, default off. `ListViewBehavior.Lanes` tells
  `WinFormsEtoPlatform.CreateListView` which control to build.
- The grid (`WinFormsListView`) is untouched. `WinFormsDesktopForm` only stopped assuming the canvas is a
  `ListView`.

## What works, and how it was checked

Checked on screen with the fake scanner (50 pages in 6 documents unless noted), driven by synthetic
mouse and keyboard input and read back through UI Automation. Screenshots are next to this file.

| Area | State |
| --- | --- |
| Headings: status icon, title, meta, collapse mark | Drawn; same code as the grid's, copied. Arrive bar and the green of a filing are wired through `SetSectionMotion` but were **not watched frame by frame**. |
| Pages: selection backplate, shadow, border, stack for a collapsed document, per-document page numbers | Works, light and dark theme (`lanes-50-dark.png`). |
| Virtualised drawing | Only visible lanes and visible cells are drawn; 19 to 31 pages per frame at 200. |
| Click, Ctrl+click, Shift+click | Works. |
| Rubber band | Works (`lanes-band.png`). Does not scroll the canvas while dragging. |
| Arrow keys, Shift+arrows, Ctrl+arrows with Ctrl+Space, Home, End | Works. Up/Down go to the page nearest above or below. Left/Right run on from one lane into the next. |
| App shortcuts on the canvas (Ctrl+A, Mod+PageDown) | Work. |
| `Selection` / `SelectionChanged` | Same contract as the grid; one event per change instead of one per item. |
| Drag and drop between documents | Works. Left half of a document's first page: `Position` 15, `AnchorIndex` 15, the page joined that document. Right half of the last page above: `Position` 14, `AnchorIndex` 13, it joined that one. Heading: front of its document. |
| Drop indicator | Works, drawn on the side of the page the drop lands on (`lanes-drop-indicator-left.png`). |
| Drag-scroll | Works both ways: sideways at a lane's ends, vertically at the canvas edges. Escape cancels. |
| `ApplyDiffs`, `SetSections`, `ScrollTo`, `RegenerateImages` | Work (scan arriving, move, zoom, Mod+PageDown). Each lane keeps its scroll position across updates, by document id. |
| `SectionClicked`, `SectionToggled` | Work (heading click selects the document, the chevron collapses it). |
| Context menu, double-click to the viewer, Ctrl+wheel zoom buttons | Work. |
| Shift+wheel scrolls the lane under the pointer | Works. |

**Not checked:** file drops from Explorer (the code is the grid's, moved over), a horizontal wheel or
touchpad pan (`WM_MOUSEHWHEEL` is handled, never exercised), touch, a second monitor at another scale,
right-to-left languages, and a Windows contrast theme -- an agent may not switch that on. Every colour
comes from `ColorScheme`, so it should follow, but nobody has looked.

**One thing seen once and not reproduced:** in the first run of the interaction test a Ctrl+click moved
the selected pages, as if it had been a drag. The threshold for starting a drag was two device pixels at
200 % scaling; it is now scaled, and three later runs with logging showed no stray drag. The cause is my
reading, not a proven one.

## Stage 1: accessibility and tests

### What a screen reader gets

The grid's native list view gives UI Automation list items for nothing; a drawn control gives one empty
pane. The first attempt, an `AccessibleObject` tree, reached UI Automation only through the MSAA bridge:
a flat list, three patterns. WinForms keeps the members that would make it more internal, so the canvas
now answers `WM_GETOBJECT` itself with a provider written against the UI Automation interfaces
(`LanesAutomation`, declared from the Windows SDK's `UIAutomationCore.h`).

Read with a native UI Automation client -- the kind Narrator is -- on 50 pages in 6 documents:

| | |
| --- | --- |
| Tree | List "Pages" > one group per document ("ORDER4701.pdf, 12 pages - Filed locally.", 1 of 6) > its pages as list items ("Page 2 of 12, ORDER4701.pdf", 2 of 12). Position and size of set are properties, not only words in the name. |
| Canvas | `Selection` (multiple), `Scroll` (vertical). |
| Document | `ExpandCollapse` where it can collapse, `Invoke` (select the document, as a click on the heading does), `Scroll` (its lane, sideways). |
| Page | `SelectionItem` (select, add, remove), `Invoke` (open in the viewer), `ScrollItem`. Bounds, off-screen, keyboard focus. |
| Each of those | Exercised through the pattern and read back: selecting, adding and removing, invoking a heading, collapsing and expanding, scrolling a lane to 100 %, bringing the last page of the last document into view, setting focus. |
| Events | Focus changed and element selected arrive for a click and for an arrow key; structure changed arrives for collapse and expand. |
| Hit testing | The element at a point on a page is that page. |
| MSAA clients | Get a list too: the system wraps the provider. |
| A page that leaves | An element kept by a client answers "no longer available" instead of turning into another page. Written that way; not exercised by the test client. |
| Names | Localized (English and German) through `UiStrings`. The grid's items have no name at all. |

### What is still open in it

- **Narrator itself was not run.** Everything above was read by a program. Whether it *sounds* right --
  what is announced on arrival, how much is read per arrow key, whether the document name on every page
  is too much -- needs a person with headphones. This is the stop before stage 2.
- **A Windows contrast theme was not looked at.** Switching it on is a system setting an agent may not
  change. Every colour comes from `ColorScheme` and the focus rectangle is the system's, so it should
  follow.
- Collapsing raises a structure change, not an `ExpandCollapseState` property change. A client watching
  only the property misses it.
- A heading cannot take keyboard focus. Mod+PageUp/PageDown step between documents and the patterns
  reach it, but Tab and the arrows do not stop on a heading.
- The drawn lane scroll indicator is not an element. The lane's `Scroll` pattern covers it for assistive
  technology; a sighted keyboard user scrolls a lane by moving through its pages.
- The older managed UI Automation client (`System.Windows.Automation`) shows the canvas as a pane, and
  tools built on it will too. That Narrator, NVDA and JAWS are not among them is my understanding, not
  something tested here.

### Tests

`LaneLayoutTests`, 39 cases, on the class the view now asks for every position: which lane and page is
under a point, **the drop position** (the same insert index meaning two different documents depending
on the page under the pointer, headings, the space after a lane's last page, gaps, scrolled lanes, an
empty canvas), Up and Down by what is on screen, bringing a page into view, scroll positions kept
across a rebuild by document, and that only what is in view is reported as visible. `dotnet test
NAPS2.Lib.Tests`: 478 passed, the 5 known failures, nothing new.

After the view was rebuilt on that class, selection, rubber band, drag and drop in both directions,
heading click and double click were run again on screen and gave the same results as before. The
scroll timings below were taken before the rebuild and not repeated.

What no test covers: the drawing, and the input handling in the control itself (which click does what
to the selection). Those were checked on screen only.

## Scroll performance at 200 pages

Debug build, 2500 x 1500 window at 200 % scaling (canvas 1422 x 1289 device pixels), thumbnail size
128, page numbers on. The view scrolled itself in 240 steps and timed each synchronous repaint
(`SCANME_LANES_BENCH`, a hook in the prototype).

| Pages | Direction | Mean | Median | 95th percentile | Worst |
| --- | --- | --- | --- | --- | --- |
| 50 | vertical | 8.4 ms | 7.8 ms | 11.6 ms | 16.2 ms |
| 50 | one lane sideways | 7.8 ms | 7.4 ms | 11.4 ms | 14.0 ms |
| 200 | vertical | 14.0 ms | 13.2 ms | 19.8 ms | 51.8 ms |
| 200 | one lane sideways | 13.7 ms | 13.4 ms | 18.0 ms | 29.4 ms |

So about 70 frames a second on average at 200 pages, 50 at the 95th percentile. One run each, on a
machine that was writing the PDFs at the time. Why 200 is slower than 50 with a similar number of pages
on screen was not investigated; a page is rescaled the first time it scrolls into view, which would fit.
The grid was not measured the same way, so there is no like-for-like comparison.

What made the difference: drawing each thumbnail at its final size once and copying it afterwards. Before
that, ten pages cost 16 ms a frame.

Not measured: memory, and the cost while a scan arrives -- every appended page lays out all lanes again
and empties the cache.

## Stage 2: what finishing still takes

| Item | Estimate |
| --- | --- |
| Whatever the Narrator session and the contrast theme turn up; the `ExpandCollapseState` event; headings in the keyboard order if wanted | 1-3 d |
| Switching in place. The toggle rebuilds the window the way a language change does: it flickers and loses the scroll position | 1-2 d |
| One copy of the heading and page drawing, shared with the grid, instead of two | 1-2 d |
| The lane scroll indicator: decide between a real scroll bar per visible lane and the drawn one, and give it hover, a larger hit area, a hint that a lane continues | 1-2 d |
| No documents at all (a profile that does not separate): every page lands in one endless lane. Needs a wrap, or the toggle disabled with a reason | 1 d |
| Layout that does not start over on every scanned page; thumbnails for off-screen pages on demand | 1-2 d |
| Right-to-left | 1-2 d |
| An icon of its own (the button borrows the flip icon), the setting in the settings dialog, administrator lock, German checked by a reader | 1 d |
| File drop, touchpad, touch, mixed scaling: test and fix | 1-2 d |
| Remove the benchmark hook; a `CLAUDE.md` section for the lanes | 0.5 d |

## Things noticed that are not part of this

- The document list shows a tooltip reading `System.Object[]` (visible in `lanes-band.png`).
- "Saving ...pdf" progress notifications stay on screen after the files are written and cover the right
  side of the canvas in both views.
