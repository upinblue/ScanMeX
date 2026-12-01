# Lanes view for the page canvas -- prototype assessment

Branch `lanes-prototype`, based on `collapse-documents`. Written 2026-12-01. Nothing here is meant to
ship as it stands.

## Recommendation

**Finish it, in two stages with a stop in between.** The view does what was asked for: at 200 pages the
grid shows less than one document per screen and the lanes show three with their headings, and every
interaction the grid has was brought across in one file of about 2,000 lines. The cost is permanent --
a second canvas means everything comctl32 gave for free now has to be kept in step by hand -- and the
largest open item is accessibility, which is the one Leonardo puts first. So: stage 1 is accessibility
and tests (below), about a week and a half; if a Narrator session on the result is not acceptable, stop
there and the grid loses nothing. Stage 2 is the remaining polish, about two more weeks.

Estimate for the whole: **3 to 4 weeks** of one person, medium risk. The risk is not in any single item;
it is in the two views drifting apart afterwards.

## What the prototype is

- `NAPS2.Lib.WinForms/EtoForms/WinForms/WinFormsLanesView.cs` -- a second `IListView<T>`, a drawn
  `Control` with one vertical scroll bar and a horizontal scroll position per lane.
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

## Accessibility

The grid's native list view gives UI Automation list items for nothing. A drawn control gives one empty
pane. What the prototype does about it, and what that bought:

- An `AccessibleObject` tree (about 250 lines): the canvas as a list named "Pages", each heading as a
  group ("ORDER4701.pdf, 12 pages - Filed locally."), each page as a list item ("Page 2 / 12,
  ORDER4701.pdf") with its bounds, selected / focused / off-screen state, and select and open actions.
- **Measured with a native UI Automation client, which is what Narrator is:** the list, 6 groups and 50
  list items are there, through UI Automation's bridge over MSAA. Items offer `SelectionItem` and
  `Invoke`; selecting one through UI Automation selects the page; keyboard focus is reported on the page.
- The page names are an improvement on the grid, whose items have no name at all.

The gap, plainly:

- **Narrator itself was not run.** The tree was read by a program, not listened to.
- Headings and pages are siblings in one flat list, not pages inside their document's group.
- No `ExpandCollapse` pattern on a heading (the state is there, the pattern is not), no `ScrollItem`, no
  position-in-set other than in the name, no `Scroll` pattern for a lane.
- Change notifications are sent but nothing confirmed a screen reader receives them.
- The lane scroll indicator is drawn, not a scroll bar: no keyboard access of its own and nothing in the
  tree. Pages are reachable by arrow keys, which scroll the lane, so nothing is unreachable.
- The older managed UI Automation client sees only a pane. Tools built on it will too.

Closing that gap properly means a real UI Automation provider for the canvas instead of the MSAA bridge:
WinForms keeps the members that would allow it internal, so it is `WM_GETOBJECT` and the provider
interfaces by hand. My estimate is 4 to 6 days including a pass with Narrator, and it is the part most
likely to overrun.

## Missing for parity, and what else finishing takes

| Item | Estimate |
| --- | --- |
| UI Automation provider, Narrator pass, contrast theme checked on screen | 4-6 d |
| Layout, hit testing and drop position moved into a class without WinForms in it, with unit tests -- today none of this view is covered by a test | 2-3 d |
| Switching in place. The toggle rebuilds the window the way a language change does: it flickers and loses the scroll position | 1-2 d |
| One copy of the heading and page drawing, shared with the grid, instead of two | 1-2 d |
| The lane scroll indicator: decide between a real scroll bar per visible lane and the drawn one, and give it hover, a larger hit area, a hint that a lane continues | 1-2 d |
| No documents at all (a profile that does not separate): every page lands in one endless lane. Needs a wrap, or the toggle disabled with a reason | 1 d |
| Layout that does not start over on every scanned page; thumbnails for off-screen pages on demand | 1-2 d |
| Right-to-left | 1-2 d |
| An icon of its own (the button borrows the flip icon), the setting in the settings dialog, administrator lock, German checked by a reader | 1 d |
| File drop, touchpad, touch, mixed scaling: test and fix | 1-2 d |

## Things noticed that are not part of this

- The document list shows a tooltip reading `System.Object[]` (visible in `lanes-band.png`).
- "Saving ...pdf" progress notifications stay on screen after the files are written and cover the right
  side of the canvas in both views.
