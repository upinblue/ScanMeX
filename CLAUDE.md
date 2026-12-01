# ScanMe

A fork of NAPS2 that adds document separation, SharePoint upload and SAP ArchiveLink upload on top of
the scanning pipeline. The upstream NAPS2 projects are unchanged in structure; the ScanMe-specific code
lives in `NAPS2.Lib/PostScan`, `NAPS2.Lib/Sap`, `NAPS2.Lib/SharePoint` and the `ScanMe.Sap` project.

## The path a scan takes

There is exactly one, and it is worth knowing by heart before changing anything downstream of scanning:

```
ScanPerformer            BarcodeDetectionPlan decides whether barcodes are decoded, and with what
                         restriction; refuses to decode rather than decode unrestricted
  -> DocumentPipeline    splits into documents, attaches their barcodes and identifying value,
     |                   puts them in the queue, then advances each as far as the profile allows
     |-> DocumentWriter          renders a document to a file *when it is needed*, from the
     |                          document's state at that moment
     |-> DocumentUploadService   one document -> SharePoint and/or SAP, aggregates the failures
     |      -> SharePointUploadService        (Microsoft Graph)
     |      -> SapArchivePostScanService      (ScanMe.Sap / HttpSapArchiveUploader)
     -> DocumentQueue    every document of the session, finished ones included
           -> DocumentPanel            the document list beside the pages
           -> DocumentUploadController the upload button, which calls DocumentPipeline.Advance
```

Autofac registers these explicitly in `CommonModule`; there is **no assembly scanning**, so a type that
nothing constructs by name is dead. A second, sink-based pipeline (`PostScanOrchestrator` plus
`AutoSaveSink`/`SharePointSink`/`SapArchiveSink`) once existed alongside this one, was never wired into
the container, and carried drifting copies of the barcode and path logic while its tests suggested the
behaviour was covered. It was deleted; don't reintroduce a parallel post-scan path.

### A document is an object, not a file

`ScannedDocument` lives from the moment a scan is split until it has reached everywhere the profile
sends it: its pages, its barcodes, the value it is filed under, its status. **The file is not part of
its identity.** It used to be — a document *was* the path auto save had already written — and that is
why a barcode corrected afterwards could not change the name the document was filed under, and why a
profile that only wanted to archive to SAP still had to nominate a folder first.

`DocumentWriter` produces the file on demand: into the profile's folder when it keeps one, otherwise
into a staging folder under `Paths.Temp` that is deleted once every target succeeded. Because the
`ScanContext` is rebuilt from the document at that moment, a correction made in the document list
reaches the file name, the SharePoint folder and the SAP object key together.

`DocumentPipeline.Advance` is the single method that takes a document further, used by both the
automatic trigger and the upload button, so the two cannot drift.

The panel is a list plus an inspector, not a card per document: the two answer different questions
("is everything through?" and "what is wrong with this one?"), and one control trying to answer both is
unreadable at panel width. It has no "upload everything" button of its own -- that one is in the toolbar,
where it belongs to the window rather than to the document being inspected. Selection runs both ways:
picking a document there selects its pages, and selecting pages that all sit in one document points the
panel at it. Finished documents stay in the list as the record that they went through, so a day's
scanning leaves a long one: **"Remove finished" clears them and takes their pages out of the window with
them** (`DocumentPipeline.RemoveFinished`). The pages go too, because pages that are already filed left
behind in the canvas would show as belonging to no document -- editable again, and draggable into a
document they have nothing to do with. Nothing is deleted from disk. In the inspector the detected barcodes are *radio buttons* -- the selected one is the
identification -- plus "own value" for free text. A "use as identification" button per row said what
would happen if you pressed it but never which barcode was actually in use.

**An edit in the inspector reaches the row and the canvas heading as it is made, and a row is refreshed
in place to do it.** All three name the document by the file it would be filed as, so the row above the
inspector and the heading over its pages have to follow the identification on every keystroke -- they
used to wait for the box to lose focus, which in practice meant selecting another document, the one
moment the answer no longer matters. What made that unavoidable was replacing the row object in the
`ObservableCollection`: Eto has no per-item replace, so it empties and refills the grid, the selection is
cleared, the selection event comes back round to the panel saying nothing is selected, and
`DocumentInspector.Show(null)` hides the panel the operator is working in -- which is why picking a
barcode used to require selecting the document again afterwards. `DocumentRow.Describe` mutates the row
the grid already holds and `GridView.Invalidate()` repaints it; the grid reads its cells through property
bindings on every paint (WinForms `VirtualMode`), so the new text appears with nothing else disturbed.
The row is found by document id rather than by position, because while the box has focus the list is
deliberately not rebuilt and a row's index need not match the queue's. Re-running the layout is the other
thing that moves the caret, so `LayoutController.Invalidate` is skipped while the box has focus -- typing
does not change which controls the inspector has.

**The panel belongs to the window, not to the app.** Changing the language does not restart ScanMe: it
builds a second `DesktopForm`, shows it and closes the first one (`DesktopForm.SetCulture`, upstream's
design). A control belongs to the window it was added to and is disposed with it, so anything holding
Eto controls has to be resolved per window -- the panel was a singleton, and the new window's first
layout pass added the labels the old window had just disposed, which killed the process on every
language change. For the same reason the window takes its subscription to `DocumentQueue.Changed` back
off in `OnClosed` and disposes the panel there: the queue outlives every window, and a closed window
still listening to it touches its own dead controls the next time a document finishes.

**A document's pages are the window's page objects, not a copy of them.** `DocumentPageTracker` points
each document at the `UiImage`s the window holds, and `DocumentWriter` reads them at the moment it
writes — so a page straightened, cropped or deleted in the window is straightened, cropped or deleted in
the archived file. It used to be a frozen list of `ProcessedImage`s tied to the window only by value
equality (storage plus transforms), which is exactly what stops holding the moment anyone edits a page:
the archived PDF kept showing the raw scan, and rotating every page of a document made it look as though
all of its pages had been deleted, which took the document out of the list. Don't reintroduce a second
copy of the pages; if a document needs its own, clone at the point of use and dispose it there.

- **A document only takes the window's pages over once all of them have arrived.** A document exists the
  moment the scan is split, while its pages are still on their way in, so a document pointed at half of
  itself would write half a document. `WindowPageCandidates` is what the two ends are matched by, and it
  is matched **by instance**: the window gets a clone of every page, and a clone is equal by value to the
  original, so value equality would tie a document to any page that shares storage with one of its own.
- **Taking them over is not a change to the document.** At that moment the window holds exactly the pages
  the scan produced, so `PageRevision` stays where it is; counting it as a change would write a second
  copy of every document that files locally and uploads on the button.
- **Changing a document's pages invalidates the file it was written from.** `WrittenUnderPageRevision` is
  the counterpart to `WrittenUnderIdentifier` for the contents rather than the name, and `EnsureFile`
  compares both. Without it a page deleted after the document had been written left a file that looks
  filed and is not what the operator is looking at.
- **A document is dropped when every one of its pages has left the window.** Finished documents are never
  dropped -- they are the record that those pages reached the archive, and clearing the window is the
  normal way to start the next batch. There is no window at all for the command line scanner, where a
  document keeps the scan's own copies for good.
- **Leaving the window and being dragged into another document are not the same thing.** A finished
  document keeps pages that are gone from the window; it has to let go of ones that are still there,
  because the document they were dropped into holds them now. Two documents claiming one page made
  `_owners` take whichever the queue reached last -- the page was drawn under the document it had just
  left, in the middle of the one it was dropped into, which reads as *that* document having been split
  at the drop position. For the same reason a document on its way out of the queue is left out of
  `_owners`: it is still in `DocumentQueue.Documents` while the map is being rebuilt and gone by the time
  the canvas redraws, and a queue change starts no new sync to put it right.

### Sections in the canvas

The pages in the middle of the window are grouped by the document they belong to, under a heading naming
it. `DocumentSectionBuilder` works out the sections -- a run of consecutive pages per document, plus one
for the pages belonging to none -- and `IListView.SetSections` hands them to the platform list view,
which on Windows means native `ListViewGroup`s. **The sections address the pages by index**, so they have
to be rebuilt after every change to the list; `DesktopForm.UpdateSections` does that from both the image
list and the document queue, because a document that finishes uploading changes its heading without a
single page having moved.

**The index is an index into the canvas, not into the image list, and the two are not the same list.**
`ImageListSyncer` throttles passive updates -- a scan arriving -- to one canvas refresh per 200 ms, so at
the end of every scan the image list holds pages the canvas has not been given yet. Sections built over
the image list therefore named pages that were not there, `WinFormsListView.SetSections` wrote groups
only as far as `Items.Count`, and the pages past the end got no group at all -- which on Windows means
the control's own default group, drawn under a heading of its own as though those pages belonged to no
document. It was permanent, because the canvas catching up produces the *same* section list and
`SetSections` takes its `SequenceEqual` early return. Display only: the document, the document list and
the archived file had the pages all along, and the heading itself said "6 page(s)" over five of them.

- **`ImageListDiffer.CurrentPages` is what the canvas holds** -- the pages the diffs handed out so far
  bring it to -- and `DesktopForm.CanvasPages` is what everything positional is worked out over:
  `UpdateSections`, and `ListViewSectionClicked`, which turns a heading into a selection by index.
- **A queue change flushes the canvas before it rebuilds the sections.** `DocumentQueue.Changed` fires
  because a scan has just been split, and the pages the new documents head are exactly the ones still
  waiting on the throttle. `ImageListSyncer.Flush` lets them through first; it runs the callback on the
  calling thread, so it may only be called from the thread the callback otherwise runs on.
- **More documents used to hide it.** `DocumentQueue.Add` raises `Changed` per document, so a split into
  five documents put five full rebuilds between the end of the scan and the sync that adopts the pages --
  long enough for the throttle to fire. One document had no such delay and failed every time, which is
  why a customer saw a stack separate correctly and a single document lose its last page.
- The clamp in `SetSections` stays as a guard -- an exception thrown out of a repaint would be worse --
  but it now says so in the console. A page drawn outside its document with nothing reporting why is the
  silent nothing this app exists to prevent.

Four things about the WinForms side, each of them measured on a throwaway harness rather than assumed:

- **The native group heading is never used.** comctl32 draws it in the light Explorer blue whatever the
  window's theme is, and `SetWindowTheme(…, "DarkMode_Explorer")` changes nothing about it. The heading
  text is set to a blank, and `WinFormsListView.DrawSectionHeaders` paints the real one into the band the
  group reserves, in `ColorScheme` colours. The band's position comes from `ListViewGroups.HeaderBounds`,
  which reaches through a non-public property for the group's native id and returns null rather than
  throwing if a future runtime renames it -- the caller then derives the band from the items instead.
- **The native insertion mark stops being drawn as soon as items are grouped.** That is why the drop
  position is drawn by `DrawDropIndicator` instead. Don't put `InsertionMark` back; it works only in the
  ungrouped case, which is no longer the normal one.
- **Never collapse a native group.** Reading `ListViewItem.Bounds` for an item inside a collapsed group
  does not return -- the process hangs -- and `GetDragIndex` reads exactly those bounds on every drag.
  Documents *can* be collapsed, but not this way: see **Collapsing a document** below.
- **A grouped list view never scrolls sideways.** Measured on a throwaway list of three groups of twenty
  items: ungrouped with `Alignment = Left` it gets a horizontal scroll bar (and fills column by column,
  not row by row); grouped, `Alignment` only changes the fill order inside each group, the scroll bar
  stays vertical, and the items past the right edge are simply cut off. "One row per document that
  scrolls sideways" is therefore not something this control can be configured into; it needs a canvas
  of its own.
- **A section is a range, not a set.** Because a document is a run of consecutive pages, the flat item
  index still says where a page is on screen, and everything addressing pages by position -- `MoveTo`,
  the drop index, the selection, `ApplyDiffs` -- keeps working untouched. This was verified for the
  grouped case: display order and item order stay identical.

Page numbers are per document (`2 / 4`), not per batch, wherever there are sections: which page of this
document it is answers the question the operator has.

### Collapsing a document

A collapsed document is drawn as its first page alone, as a stack, under a heading that still says how
many pages it has. With a long batch that is the overview: "Collapse all documents" leaves one tile per
document. The mark in the heading, the Document menu, the canvas context menu and `Alt+Shift+-` all go
through `DesktopForm.SetCollapsed`.

- **It is a filter in front of the canvas, nothing else.** `DocumentCollapse.IsHidden` is handed to
  `ImageListSyncer`/`ImageListDiffer`, which leave the hidden pages out of what the canvas is given. A
  collapse therefore reaches the list view as an ordinary diff -- items replaced and trimmed, as if the
  pages had been deleted -- and the pages stay in the image list, in their document and in the file that
  is written. The tracker, the writer and the uploads do not know a document is collapsed.
- **So the canvas and the image list are different lists for a second reason.** Besides trailing during a
  scan, `CanvasPages` is now shorter whenever something is collapsed. A position from the list view has
  to be translated before anything is moved: `CanvasProjection.ToInsertIndex` for where a drop inserts
  ("in front of the page shown there", which is behind every hidden page of a collapsed document shown
  just before it) and `ToItemIndex` for the page the pointer was over. `DragMoveImages` is the one place
  that does it; anything new that takes an index from the list view has to do the same.
- **The tile stands for the whole document.** `DocumentCollapse.ExpandSelection` turns a selection that
  touches a collapsed document into all of its pages -- on a click (`ListViewSelectionChanged`), on a
  heading click and on a step with `Mod+PageDown`. Deleting, rotating or dragging the tile then does to
  the document what it looks like it does; a tile acting as its own cover sheet would delete one page of
  twelve and say nothing. Collapsing a document that holds part of the selection selects the rest of it
  on the way down for the same reason.
- **A selected page is never hidden on its own.** Move up and Move down step a page into the document
  next door, and if that one is collapsed the page would be selected and out of sight.
  `RevealPartlySelected` runs after every change to the selection and to the image list and opens any
  collapsed document that holds some but not all of the selection.
- **What a drag means does not change.** Pages that move join the document they land in, so dragging a
  tile onto another document merges the two -- exactly as dragging all of its pages there does when it
  is open. Documents cannot be reordered by dragging, collapsed or not.
- **The heading counts the document, not the canvas.** A collapsed section has one item and
  `ListViewSection.CollapsedLabel` says "16 pages" under it in place of `1 / 1`; the builder takes the
  count from `DocumentCollapse.PagesInWindow`.
- **A document with one page has no mark**, and one that shrinks to a single page is simply that page:
  `IsCollapsed` is false for it whatever was asked.
- **The state belongs to the app, not the window** (`SingleInstance`, like the queue), so it survives the
  window being rebuilt for a language change; the window takes its subscription to
  `DocumentCollapse.Changed` back off in `OnClosed`. It is not saved between sessions.
- **"Collapse documents once they are archived"** (`CollapseArchivedDocuments`, off by default) folds a
  document away when it reaches an archive -- once. `CollapseArchived` remembers which documents it has
  done, so one the operator opened again does not snap shut on the next change to the queue.
- The mark is two strokes drawn by `DrawCollapseMark`, not an icon: it is painted for every heading on
  every scroll step and takes its colour from the theme.

### Moving a page from one document to another

You drag it there. `DocumentPageAssignment.Normalize` works out what that means, and it is deliberately
the one place that decides:

- **Position decides, and the pages that moved are the ones that adapt.** The commands that know which
  pages they acted on say so -- the drop and Move up/Move down, all through
  `ImageListActions.ReportMove` -> `DocumentPageTracker.ReportMove`, only after the guards have let the
  change through, and the hint is taken by the very next sync and never left lying around. Everything
  else (interleave, reverse, undo) is read back out of the new order instead: everything outside the
  longest subsequence still in its old relative order, so moving one page past ten others moves one page
  rather than eleven. **Reading it back is ambiguous for exactly the move that matters** -- for a short
  move across a document boundary, "this page went up" and "the one above it went down" describe the same
  result, and the longest-run reading settles it in favour of whichever document has more pages. The page
  that stayed put then changed document while the moved one kept its own, which is what "the pages swap
  instead of merging" was.
- **A drop is decided by the page the pointer was over, not by the insert position.** The boundary
  between two documents is *one* index: "after the last page of this one" and "before the first page of
  the next" are the same number, so nothing derived from the resulting order can tell them apart. It
  always picked the document above, and a page dragged to the front of a document therefore joined the
  one before it and came to rest at its end -- and when the page came from that document to begin with,
  the order did not change at all and nothing happened whatsoever. The item under the pointer settles it
  and is what the operator is looking at: `WinFormsListView.GetDragPosition` reports it as
  `DropEventArgs.AnchorIndex` (the item hit, or a section's first page for a drop on its heading),
  `ImageListActions` turns it into the page both the guard and the rule are given, and
  `DocumentPageAssignment.Normalize` takes `droppedOnto`. **Drop on the left half of a page and the
  pages join its document; drop on the right half of the page above and they join that one** -- which is
  how two documents are merged by dragging. `DrawDropIndicator` follows the same anchor, so the bar is
  drawn inside the section the pages will land in rather than at the next section's first page.
- **A drop is believed even when nothing moved.** Dragging a document's last page onto the front of the
  one below it leaves the order exactly as it was, and it is still the move the operator made. This is
  the one place a named page that went nowhere is still reassigned, and it is safe only because the
  pointer says which document is meant: dropping a document back on its own section names its own
  document and changes nothing.
- **Being named by a command is not the same as having gone anywhere -- for Move up and Move down.**
  Those name a page and can move it nowhere: Move up on the top page, Move down on the last one. What
  counts there is a page's place among the pages that were *not* named -- those are the ones it can be
  said to have moved past, and the ones it takes its new document from. It also settles the case where
  every page is named: nothing is left to have moved past, so nothing is reassigned.
- **New pages never adopt a neighbour.** A page that was not in the window before is a page that has just
  been scanned (it belongs to the document the scan was split into) or imported (it belongs to none until
  someone drags it somewhere). Only pages that were already there and moved are reassigned.
- **Every document comes out as one run.** `MakeRunsContiguous` guarantees the invariant the canvas
  draws: a document left with pages in several places keeps its longest run and the others join what they
  now sit behind. Without it a wholesale reorder (interleave, reverse) would draw one document as several
  sections under the same heading.
- **A document whose pages all went elsewhere is dropped**, the same as one whose pages were deleted.

`ImageListActions` is where the two refusals live, because it is the one chokepoint both the keyboard and
the drop go through:

- **The pages of a document that reached an archive cannot be deleted or moved.** They are the record
  that exactly those pages are in there, so an edit that appears to work while the archive stays as it
  was would be worse than one that is refused. **Reaching an archive, not being finished**
  (`ScannedDocument.IsFiledRemotely`): a profile that only files into a folder finishes a document the
  moment it is written, and locking those would leave anyone who uploads nowhere unable to edit a page at
  all. A mixed selection deletes the rest and says how many stayed. **Clearing the window is not an
  edit** and is deliberately not caught: it is how the next batch starts, and a finished document keeps
  its own record either way.
- **A document being written or uploaded at this moment is left alone too.** With automatic upload that
  happens while the operator carries on working, so its pages are in use.
- **Pages do not move between documents of different profiles.** The profile decides the folder, the
  name and the archive, so that one drag would change all three with nothing on screen saying so.
- Both refusals go to the console *and* to `INotify.Refused`, which is what the notification channel was
  generalized for (`MessageNotification`, formerly `UploadNotification`): a refused edit that says
  nothing is exactly the silent nothing this app exists to make visible.

The guard asks the same page the rule does -- the one above the drop position -- so the two cannot
disagree about where a drop at a boundary would land.

**"The same profile" means the same profile object.** Both the drop guard and the merge compare by
reference, which is what two scans with one profile give you. A profile edited between the two scans can
therefore refuse a merge that would have been fine; refusing is the conservative direction, since the
profile is what decides the folder, the name and the archive.

### Getting around a long batch

With two hundred pages in the window the way to the tenth document was the scroll wheel. Three things
shorten it, and none of them is a second view of the pages:

- **Picking a document in the list brings its heading into view** (`DocumentPanel.DocumentPicked` ->
  `IListView.ScrollTo`). Only in that direction: pages clicked in the canvas point the list at their
  document without scrolling anything, because the operator is already looking at them.
  `EnsureVisible` alone leaves the heading cut off above the first page, so `ScrollTo` nudges the list
  down by what is missing of the band (`ListViewGroups.ScrollBy`, LVM_SCROLL, pixels in icon view).
- **`Mod+PageUp` / `Mod+PageDown` step from document to document** (also in the Document menu).
  `DocumentNavigation.Target` decides where a step lands: from the far end of the selection in the
  direction of travel, from outside the list when nothing is selected, and never wrapping round --
  holding the key down has to come to rest on the last document. A step selects the document's pages,
  which is what points the list and the inspector at it.
- **The document list grows with the window**, up to 40 % of its height (`DocumentPanel.ListHeight`,
  through `LayoutControl.DynamicMaxHeight`); it used to be six rows whatever the window's size. Still a
  cap rather than `Scale()`: the inspector is the part that is worked in.

**The page-number toggle sits beside the zoom buttons** and is the same setting as the check box in the
settings dialog (`ShowPageNumbers`), so each has to tell the other (`DesktopForm.PageNumbersChanged`).
It is drawn as selection -- the tint of a selected page -- not as an accent fill, and its accessible
name carries the state, because a plain button has no checked state for a screen reader to read. It is
left out when an administrator has locked the setting. **`WinFormsDesktopForm` overrides
`GetControlButtons`**, so a button added only to the base class's row never appears on Windows.

The corner buttons share a row with the notification column, so notifications taller than the window
push them off its bottom edge. A batch no longer does that -- see **What a batch says while it is
filed** -- but a run of *failed* uploads still can: each of those keeps a card of its own.

### Lanes: one row per document

The canvas has a second view, behind the toggle beside the page-number button and the check box in the
settings dialog (`ShowDocumentLanes`, off by default): every document is one row of pages that scrolls
sideways on its own, rows stacked. At 200 pages the grid shows less than one document per screen and the
rows show three, headings included. The grid is still the default and **its pixels are pinned**: the
50- and 200-page canvases were compared pixel by pixel against a build without the lanes, plain, with
numbers, selected and collapsed, and nothing differs (`docs/reviews/2026-12-01-document-lanes.md`).

- **Three files carry it, and none of them knows WinForms but the last two.** `LaneLayout` (in `NAPS2.Lib`)
  says where everything is and what a point means -- lanes, cells, hit testing, **the drop position**,
  the neighbour for Up and Down, scrolling, the scroll thumb. `WinFormsLanesView` draws and takes the
  input; `LanesAutomation` is what a screen reader sees. It is a canvas of its own because a grouped
  comctl32 list view never scrolls sideways (see *Sections in the canvas*).
- **`DropEventArgs.Position` and `AnchorIndex` mean exactly what `WinFormsListView.GetDragPosition`
  reports.** The left half of a page joins its document, the right half of the page before joins that
  one, past a row's end is after its last page. `LaneLayoutTests` pins it; extend it, never loosen it,
  because a wrong answer files a page under the wrong document with nothing on screen saying so.
- **One copy of how the canvas looks.** `PageCanvasPainter` draws a page (shadow, selection, stack, number),
  a heading, the drop bar and the empty state for both views; `PageCanvasGeometry` (in `NAPS2.Lib`, tested)
  decides a page's size and number. The geometry -- where things are -- stays with whoever lays the pages
  out. Change a measure in the painter and you have changed the grid too.
- **Switching is in place** (`DesktopForm.SwitchCanvas`). The canvas sits in a `CanvasHost`, and the new
  view is given `CanvasPages` -- not the image list, for the reason given under *Sections in the canvas* --
  with the selection, and the pages that were on screen are scrolled back into view
  (`IListView.GetVisibleRange`). Rebuilding the window, as a language change does, flickered and lost the
  scroll position. `CanvasHost` has to be a subclass: `GetPreferredSize` treats a plain `Panel` as its
  content, and a list view's preferred size is its content's, which pushed the bottom of every panel off the
  screen.
- **No documents means wrapped rows, not one endless row.** With no section at all -- imported pages, or a
  profile that saves and uploads nothing, so no document exists -- `LaneLayout.IsWrapped` breaks the pages
  into rows that fit the view, follows the width, and reserves no scroll strip. They are ordinary lanes, so
  nothing downstream has a case of its own. Disabling the toggle was weighed and rejected: the setting is a
  standing preference, so a scan that arrives without documents, or "Remove finished", would have to swap
  the view under the operator, or leave a toggle that says on over a canvas that is not.
- **The scroll bar of a lane is drawn, not a window per lane.** It is the Windows 11 list view's pattern: a
  hairline that thickens, with its track, under the pointer. Native `HScrollBar`s would be classic comctl32
  bars (the reason `FluentProgressBar` is drawn), child windows moved on every vertical scroll step, and a
  second UI Automation element for what the lane's `Scroll` pattern already says. The strip it lives in is
  the whole hit area (16 epx for a 3 epx hairline), a click in the track pages the lane, and **the pages
  fade into the canvas at an edge there is more behind** -- without that a page cut in half looks like the
  end of the row.
- **Right to left is mirrored at the edge.** `LaneLayout` works in logical coordinates from the start of a
  lane; the view turns pointer positions into them (`Logical`) and layout rectangles into device ones
  (`Dev`), so the layout and its tests know nothing of the language. The vertical bar docks left, the arrow
  keys and a horizontal wheel flip, and the heading is laid out from the right (`DrawHeading(..., rtl)`;
  the grid never asks for that -- its native control draws left to right whatever the language).
  The two formulas are `LaneLayout.MirrorX` and `LaneLayout.Mirror`, so `LaneLayoutTests` pins the part
  that matters: right to left, the right half of a page on screen is *before* it. Driven in Hebrew --
  arrows, Home/End, Shift+arrows, the rubber band, the four drop positions, the thumb, a horizontal
  wheel -- and nothing needed changing.
- **A heading does not take keyboard focus, on purpose.** The grid's headings cannot either (they are
  native groups that are never made collapsible, see *Sections in the canvas*), so a focus stop in the
  rows alone would make the arrow keys mean different things in two views of the same canvas, cost one
  extra key press per document on every walk down the batch, and break "Down goes to the page under
  this one". Nothing a heading does is out of the keyboard's reach: `Mod+PageUp`/`PageDown` takes hold
  of a document as a click on its heading does, `Alt+Shift+-` and the Document menu collapse it, and
  a screen reader reaches the heading's two actions through the document group's `Invoke` and
  `ExpandCollapse` patterns without focus.
- **Collapsing or expanding a document raises `ExpandCollapseState` on its group**
  (`LanesAutomation.RaiseExpandCollapseChanges`), compared against what each document was at the last
  structure change, so the heading's mark, the menu, the shortcut and a client's own `Expand` all
  announce it. A structure change alone only says the tree is stale. Read back by a native
  `IUIAutomation` client in a process of its own: one event per change, with the right document and
  value, for the heading's mark, the shortcut and a client's own `Expand` and `Collapse`.
- **The lock needs nothing in `ConfigSerializer`.** The entries there for `ShowPageNumbers` only convert the
  pre-XML settings file, which never had this setting; an element with `mode="override"` in the application
  config locks it, and `DocumentLanesConfigTests` says so. The toolbar button is left out when it is locked.
- **A sideways swipe on a touch screen scrolls the row under the finger.** Windows pans a window by
  one finger only up and down unless asked, and hands a sideways swipe on as a mouse drag -- in both
  views that picked up the page under the finger and dropped it further along, possibly in another
  document. The rows ask for single-finger pans both ways in `WM_GESTURENOTIFY` and follow `WM_GESTURE`
  themselves; `LaneLayout.BeginPan`/`MovePan` decide the lane and lock the axis on the first movement
  past the slop, so a row does not drift up and down while it is swiped. Taps and press-and-hold still
  reach the mouse handlers through the gesture engine. Seen with injected touch (`InjectTouchInput`, no
  touch screen was available) in Hebrew: a tap selects, a vertical swipe scrolls the canvas, a sideways
  one scrolls one row and moves nothing. Press-and-hold for the context menu was not tried. The grid
  still turns a sideways swipe into a drag; it scrolls up and down and changing it was out of scope.
- **Cost while a scan arrives was measured at 1000 pages, and no change was justified.** 50 documents of
  20 pages from the fake scanner, Debug, i5-14400, window 3600 x 2200 at 200 %. Lanes: 99 canvas updates
  took 750 ms in all, 21 ms at most, 5-11 ms each at the end. Timed on its own in three more runs,
  laying out again (`Relayout`) was 22 ms at most per update and 0.2-0.8 s over a whole scan. The grid, same
  scan: 78 updates, 1.5 s, 72 ms at most, about 21 ms each at the end. Repaints of the rows cost 27 ms on
  average and 52 at most. Two runs of the same scan differed by a factor of eight in total update time
  (750 ms against 6.4 s): what varies is fetching the thumbnails of the new pages while the scan's own
  processing has the cores, which both views do, not the layout. So `Relayout` stays a full rebuild.
- **Not looked at by a person:** Narrator, a Windows contrast theme, a real touch screen or precision
  touchpad, and a second monitor at another scale (only one monitor, at 200 %, was available). Every
  colour is `ColorScheme`'s, the focus rectangle is the system's, and the view follows
  `AttachDpiDependency`, so none of it should differ -- but nobody has looked.

### Pasting pages

A paste goes directly behind the selection -- behind its last page in window order -- and the pasted
pages join the document of the page they are put behind (`DesktopImagesController.ReceivePastedImage`,
`DocumentPageTracker.ReportInsert`). They used to go to the end of the window like a scan.

- **Putting them there is only half of it.** A new page belongs to no document, and one of those in the
  middle of a document cuts it into two runs; `MakeRunsContiguous` then keeps the longer one and the
  shorter one stops belonging to the document, for pages nobody touched. This is the one case where a
  new page adopts a neighbour, and it is safe because the operator named the neighbour.
- **The position is decided once, when the paste starts.** The pages arrive one at a time as they are
  decoded, each with a sync of its own, which is why the hint is kept per page rather than for "the next
  sync" the way a move's is.
- **A paste into an archived document, or one being filed right now, goes behind that document** and
  belongs to none. With nothing selected it goes to the end, as before. Both say so in the console.
- A drop from another ScanMe window still goes to the end, whatever the drop position: it comes in
  through the same import and has not been given the anchor a drop inside the window has.

### Splitting and merging documents

`DocumentEditor` is what a missed separator sheet costs to repair -- and a sheet that separated where it
should not have. "Split document here" makes the topmost selected page the first page of a new document
which takes everything to the end of the one it was in; "merge with previous document" gives a document
to the one directly above it. Both are in the canvas context menu and on `Mod+Shift+T` / `Mod+Shift+M`.

- **The identification follows the pages.** Both operations re-run `DocumentPipeline.AttachBarcodes`, the
  same method the scan uses, over each affected document's pages. Split a stack and the half that keeps
  the cover sheet keeps the order number, while the half without it stops claiming a barcode that left
  with the other half. Nothing is decoded again -- the barcodes were read when the pages were scanned, so
  this only picks among them the way the scan did.
- **A value typed by hand outlives it**, because it was a correction of exactly this. `Reidentify` puts a
  `Manual` identification back after refreshing the barcodes.
- **A document split off is inserted after the one it came from**, not appended: the list reads in page
  order, and the bottom of the list is where the next scan goes.
- Splitting at a document's first page is not offered (it would produce nothing), nor is anything on an
  archived document, nor merging across profiles -- the same rules the drag follows.

### A document with nowhere to upload to is finished when it is written

A profile that files locally and has no archive target used to leave its documents `Pending` for ever.
Nothing could take them further, but they still counted as ready to upload -- so the upload button stayed
lit, and pressing it ran them through `Advance`, which wrote nothing new and left them pending, whereupon
the controller counted them as not `Done` and reported that the upload had **failed**. For a document
that had been filed exactly as asked.

`Advance` now finishes them as soon as the file is written, and everything downstream follows: the button
is disabled because there is nothing to upload, the counts are right, and the status line reads "Filed
locally" instead of naming a queue that does not exist.

- **Cleanup only applies to a document that actually went somewhere.** `CleanupAfterCompletion` defaults
  to **on**, so finishing these documents would otherwise have started clearing the window after every
  scan for every profile that just files into a folder -- and the window is the one place a scan can
  still be looked at and corrected.
- **Correcting a filed document puts it back in the queue.** Change its pages and `DocumentPageTracker`
  sets it back to `Pending`; change its identification and `DocumentInspector` does. Either way the
  status says the file on disk is out of date and the upload button has something to do again -- it
  writes the corrected version **next to** the old one, because a file in the operator's own folder is
  theirs.

### Saving, uploading and the trigger are three settings, not one

`DocumentWorkflowSettings` carries `SaveLocally` + `LocalFolder`, the upload targets (on the profile),
and `UploadTrigger` independently. "Keep nothing locally, upload on the button" is therefore a
combination that can simply be selected. `EnableAutoSave` and `AutoSaveSettings` still exist, are
written from the workflow on save, and are read only by the command line scanner — don't edit them
directly from the UI.

**`DocumentWorkflowSettings.Version` guards the migration.** A profile written before the split has no
`SaveLocally` in its file, and taking the deserialized `false` at face value would stop saving for a
profile that had been saving all along; `ForProfile` fills it in from the legacy settings and stamps the
version so it happens once. `SeparationMode.None` used to mean "ask the auto save separator", so a
stored `None` is re-read through the legacy separator — otherwise every one-file-per-page profile
silently starts merging a day's pages into one file. `DocumentWorkflowMigrationTests` pins all of this.

---

## The diagnostic console — read this before changing scan, barcode, separation or upload code

There is a console window (toolbar button "Konsole" / "Console") that shows a running log of everything
that happens to a scan. It exists because the failure mode operators hit is not a crash — it is a step
that quietly does nothing, with no way to tell which one.

**Rule: every step in the scan → barcode → separation → save → upload chain must report itself to the
console, including when it decides to do nothing.**

If you add, move or change a step in that chain and it can succeed, fail, be skipped, or find nothing,
it needs a line in the console. A silent `return`, a `continue` past an empty result, or an `if` whose
else-branch does nothing are exactly the cases that must be logged. Reviewers should treat a new
early-return in this chain without a console line as an incomplete change.

### How to log

In `NAPS2.Lib` (and anything referencing it), use `NAPS2.Logging.ScanConsole` — it is a global using, so
no `using` is needed:

```csharp
ScanConsole.Scan("Page 3 received.");
ScanConsole.Barcode("Page 3: no barcode detected.");
ScanConsole.Document("Document 2: 4 page(s) -> 'C:\\Scans\\4711.pdf'");
ScanConsole.Upload("No upload target enabled for '4711.pdf'; the file stays local.");
ScanConsole.Profile("Auto save is disabled, so this scan is not saved or uploaded automatically.");
ScanConsole.App("ScanMe 1.0.5.0 started.");
```

Pick the category that matches what the line is about; they are only a prefix, but they make the console
readable. Write full sentences in English, name the file/page/document the line is about, and quote
values so an empty string is visibly empty.

In `NAPS2.Sdk` and other projects that cannot reference `NAPS2.Lib`, log through the injected
`ILogger` (usually `ScanningContext.Logger`) at Debug level. It is the same logger instance, so it ends
up in the same console.

### How it is wired

- `ScanConsole.*` writes to `Log.Logger` at **Debug** level.
- `NLogConfig.CreateLogger` registers `ConsoleLogTarget` with a `Trace`-level rule and **no filter**, so
  the console records everything regardless of the "enable debug logging" setting. The debug *file* is
  still gated by that setting.
- `ConsoleLogTarget` appends to `ConsoleLog`, a capped in-memory ring buffer (`ConsoleLog.MaxLines`).
  Nothing from the console is written to disk.
- `ConsoleForm` polls `ConsoleLog.ReadFrom(cursor)` on a UI timer. It deliberately does **not** subscribe
  to an event: logging happens on scanner and upload threads, and they must never block on the UI thread.
- Because the target sits in the NLog pipeline, plain `Log.Logger.LogInformation(...)` /
  `Log.ErrorException(...)` calls anywhere in the app already show up. `ScanConsole` exists to make the
  scan-specific events deliberate and greppable, not because the pipeline needs it.

### Do not

- Do not use `Debug.WriteLine` for diagnostics that matter. It is `[Conditional("DEBUG")]` and vanishes
  from the shipped Release/MSI build — which is the build operators actually run. This bit the SharePoint
  upload code once already.
- Do not log passwords, client secrets, tokens or full request bodies. `SharePointUploadService` masks
  tenant/client IDs and logs only the length of the secret; keep it that way.
- Do not log inside a tight per-percent or per-pixel loop. Log stage changes, not progress ticks.

---

## Archiving invariants

- **The barcode that separated a document is the value it is archived under.** It names the file *and*
  supplies the SAP object key (`SapObjectKeyResolver.FromScannedBarcodes` prefers it over the pages'
  primary barcodes). Deriving the key separately lets the file name and the archive key drift apart,
  which is unnoticeable after the fact — don't reintroduce a second derivation path.
- **A file already on disk is only reusable while it still carries the name the document would get now.**
  `DocumentPipeline.EnsureFile` compares `ScannedDocument.WrittenUnderIdentifier` against the current
  identification and writes again when they differ. Without that comparison the file was reused verbatim
  while the SharePoint folder and the SAP object key were re-expanded at upload time, so a correction made
  after the document had been written (a profile that files locally and uploads on the button, or a retry
  after a failed upload) reached the archive key and not the name. A staging copy is replaced; a file in
  the operator's folder is left where it is and a second one written, because that file is theirs.
- **A page's *primary* barcode is not "the" barcode of the page.** It is only the first decoded barcode
  matching the profile's symbologies, so on a sheet with several Code 39 codes it comes down to reading
  order. Whenever a regex is configured, it — not the primary — decides which barcode is meant, and the
  code has to look at `Barcode.GetAllValues()` rather than `DetectedText`. `DocumentSeparator`,
  `FileNamePlaceholders.$(barcode)` and `SapObjectKeyResolver` all follow this rule; keep it that way.
- **A repeated separator barcode continues the document; it does not start a copy of it.** The papers of
  one process order carry the order barcode on every cover sheet they contain — accompanying document,
  route cards, manufacturing instruction, storage slip — so splitting at each of them yields several
  files with identical names, which is indistinguishable from a duplicate scan afterwards.
  `DocumentWorkflowSettings.NewDocumentOnlyOnValueChange` (default on) is what prevents that, and a stack
  of several orders still splits where the order number changes. Patch-T sheets carry no value to compare
  and always separate.
- **A document that fails stays in `DocumentQueue` as `Failed`**, whether the trigger was manual or
  automatic, so it can be retried from the upload button or from its own row in the document list. A
  failed upload must never be a dead end. `DocumentPipelineUploadTests` pins this down, along with the
  other half of it: a document that failed to *write* has nothing to upload and must not be uploaded.
- **A document whose identification is missing is held back, not filed under a stand-in name.** Only
  when the profile sets `RequireIdentifier`; the upload button then uploads the rest and says how many
  it left alone. A wrongly named document in an archive is not something anyone finds again.
- **One target failing does not stop the other.** `DocumentUploadService` attempts every enabled target
  and joins the failures into one message, so a SharePoint outage still lets the document reach SAP.
  `UploadToSharePointAsync`/`UploadToSapAsync` are `protected virtual` purely so
  `DocumentUploadServiceTests` can drive that logic without a reachable tenant or gateway.
- **A staging file is only deleted once every target succeeded.** For a profile with `SaveLocally` off
  it is the only copy of the scan, so removing it after a failure would destroy a document that never
  reached the archive. `ScannedDocument.DiscardStagingFile` only ever touches the temporary copy — a
  file in the operator's own folder is theirs.
- **Patch-T separator sheets are never part of the document.** They are reusable blank cards, so
  `KeepsSeparatorPage()` ignores `KeepSeparatorPage` for patch-T; the setting only means something for
  barcode separation, where the sheet carrying the order number is the document's own cover sheet.
- Uploads **and the writes before them** use `ShowBackgroundProgress`, not `ShowProgress`: a batch
  produces one of each per document and modal dialogs would block the window throughout. The write used
  `ShowProgress`, which is modal until the operator has once chosen "run in background".
- **Progress is reported through `InlineProgress<T>`, not `Progress<T>`.** An upload runs on a background
  thread with no synchronization context, so `Progress<T>` posts its callbacks to the thread pool: they
  can arrive out of order or after the upload has finished, which shows as a bar that jumps backwards or
  a finished upload still reading "uploading". Both the SharePoint and the SAP operation report inline.
- **An uploader that owns an `HttpClient` has to be disposed.** `HttpSapArchiveUploader` is created once
  per document, so `using` it is what keeps a batch from leaving one connection pool per scan open.

## Which barcode goes where

- **`$(barcode:1)` is the barcode the profile's regex accepts, not the first one on the page.**
  `BarcodeExtractor.SelectionPattern` orders the values before the per-page cap and then promotes the
  first match to the front of the document's list; the rest stay in reading order, which is what the
  higher indexes mean. The pattern comes from `ScanProfile.GetBarcodeSelectionPattern()` — the separation
  pattern, falling back to the SAP object key regex for profiles that archive without separating.
  `$(barcode)` differs on purpose: it is the document's identifying value, so the regex's capturing group
  has been applied. Both must always name the *same* barcode.
- **One barcode regex, on the workflow.** It decides document boundaries, which barcode the variables
  yield, and -- through the document's identification -- the SAP object key, so all three necessarily
  agree. There was a second one on `SapArchiveSettings.BarcodeRegex`; a profile could then file under one
  barcode and name the file after another, and nothing afterwards showed the two had parted company.
  `ForProfile` folds the old value in for profiles that only ever set that one, and SAP's "from barcode"
  source now simply takes `ctx.DocumentId`.
- **The ArchiveLink object-type headers are not sent.** `ArObject` and `SapObject` were always optional,
  are never validated, and this installation's endpoint does not read them, so the profile dialog no
  longer offers them and saving a profile clears them. The properties stay on `SapArchiveProfileSettings`
  and `HttpSapArchiveUploader` still emits `x-sap-arobject`/`x-sap-sapobj` when something is set, so a
  profile carrying values from before keeps working -- and the console names them when it does, because
  a header going out with nowhere in the UI to see it is exactly the invisible setting to avoid.
- **`ScanProfile.NeedsBarcodeValues()` is the single gate for barcode detection.** It covers templates
  as well as separation: a file name of `$(barcode).pdf`, a SharePoint folder of `$(barcode)` or a SAP
  object id of `$(barcode)` needs the pages decoded just as much. Missing one of those doesn't fail —
  the placeholder expands to nothing and the document is filed under a name with a hole in it. Add every
  new template to `UsesBarcodePlaceholder`.
- **Detection is refused rather than run unrestricted.** `BarcodeDetectionPlan` gates it on an explicit
  symbology (or the patch-T path). With no restriction ZXing tries every format it knows, and ITF,
  Codabar and the EAN/UPC family decode the ruled tables and print noise of a real form into barcodes
  that are not on the paper — measured on a customer certificate carrying two Code 128 codes, noisy
  renderings yielded three to five, and one of the phantoms sorted ahead of the real codes and became
  the page's primary value. A profile that decodes nothing says so in the console on every scan; a
  phantom that names a file or an archive key is indistinguishable from a correct scan afterwards.
  `PhantomBarcodeTests` builds a form-shaped noisy page and pins the restricted direction.
- **EAN/UPC is the risky one.** Eight digits with no usable self-check, so it is the symbology that most
  readily reads out of noise. It stays selectable — some paperwork really carries an article code — but
  the profile dialog and the console both warn when it is on.

## Where on the page barcodes are looked for

`DocumentWorkflowSettings.RestrictBarcodeArea` + `BarcodeArea` (a `BarcodeSearchArea`, four fractions of
the page) restrict detection to part of the sheet, and `BarcodeSearchAreaPicker` is how it is drawn --
a page in A4 proportions with the rectangle on it, three presets and the percentages written underneath.
Paperwork that always carries its barcode in the same place can have the rest of the sheet ignored, which
is the strongest defence there is against a phantom read out of a ruled table: what isn't looked at can't
decode.

- **Off is what every profile written before this existed reads as**, because neither element is in
  those files and both default to "no restriction". A restriction arriving with an update would quietly
  stop a working profile from seeing its barcode, which is the failure this feature exists to prevent,
  not to cause.
- **`GetBarcodeSearchArea()` is the only thing anything downstream asks.** It returns null -- the whole
  page -- when the box is off, when the area covers the page anyway, and when a stored area has collapsed
  to nothing. That last one can only come from a hand-edited profile, and honouring it would mean
  decoding nothing at all; the same reasoning makes `BarcodeDetector` fall back to the whole page when
  the crop can't be made. **The area is kept while the box is off** so unticking and re-ticking doesn't
  lose the rectangle.
- **The crop is a copy, and the page belongs to the caller.** `BarcodeDetector.CropToSearchArea` builds
  it with `CopyBitwiseImageOp` rather than `image.Copy().PerformTransform(new CropTransform(...))`:
  `PerformTransform` consumes what it is given -- it would take the scan with it -- and the copy route
  allocates a full-size copy of a 300 dpi page to throw most of it away, on every page of every scan.
  The crop is disposed as soon as the passes are done with it.
- **Positions stay relative to whatever was decoded.** Every barcode found came out of the same crop, so
  their order in it is their order on the page and the primary is still the topmost-leftmost one.
- **Every scan says which area is in force**, and says so when a restriction is enabled but covers the
  whole page. A barcode outside the area is not detected, and the document that results is
  indistinguishable from paper that carried no barcode at all -- the console line is the only thing that
  says why. `BarcodeSearchAreaTests` and `BarcodeSearchAreaDetectionTests` pin both directions.

## Barcode strictness, and the damaged stop guard

`DocumentWorkflowSettings.BarcodeStrictness` (a slider under the profile's barcode types) decides how
damaged a printed barcode may be and still be accepted. `Strict` is the default, is what the enum's zero
value gives every profile written before the setting existed, and is exactly the old behaviour — so
nothing starts accepting damaged barcodes because of an update.

The two lowered levels add `DamagedCode39Reader`, a second pass that recovers Code 39 symbols ZXing
throws away. It exists for a measured defect: on a customer's process-order cover sheets the data
characters and the start guard decode perfectly, but in the stop guard the edge between the fourth and
fifth element sits ~1.5 modules too far right (the space 2.5 modules instead of 1, the bar 1.5 instead of
3, total width unchanged), so the character matches no Code 39 pattern and ZXing discards the whole
symbol. The same defect is on every sheet from that source, at the same *character* rather than at a
fixed place on the page, so it comes from whatever prints them — ZXing.Net, zxing-cpp and ZBar all refuse
those sheets.

- **Code 39 only, and never patch-T.** Code 128, EAN and UPC carry a check character, so tolerating one
  means overruling the code's own statement that it was misread. A patch-T sheet is a reusable blank card
  carrying a fixed word: a damaged one gets replaced, and accepting one would separate in the wrong place.
- **The guards are the whole design, and they are calibrated, not guessed.** An intact `*` start guard to
  anchor on, every data character decoding cleanly, a terminating group that is character-shaped and
  followed by a quiet zone, a minimum length, and confirmation across scan lines. Measured with only the
  geometry guards active, over the customer's eight pages and a form-shaped noisy page under four noise
  seeds: a real barcode is 14 characters agreed on by 35 scan lines, while the longest thing print noise
  produces is 3 characters on at most 5 lines. **Length is the guard that does the work** — the scan-line
  count narrows the gap but decides nothing on its own. A tolerant reader without the geometry guards
  reads five phantoms (`ZZ`, `$`, `Z`, `M`, `%/%$/`) out of the customer's own document.
- **Recovered values are merged, not used as a fallback.** A page can carry a readable Code 128 next to a
  damaged Code 39, and a pass that only ran when the page yielded nothing would drop the second one
  silently. They join the page's list in reading order and de-duplicate against the strict results;
  `BarcodeValue.IsRecovered` is only true when no pass read the symbol properly.
- **A recovered value is named in the console, one line per value**, because it names files and archive
  keys like any other and nothing on the finished document says a lowered setting let it through.
  `DamagedCode39Tests` and `PhantomBarcodeTests.LoweringTheStrictnessDoesNotInventBarcodesOnANoisyForm`
  pin both directions; the second one is the one that matters.

## SharePoint upload

Graph addresses a drive item by path as `root:/{folder}/{name}:/content` — **one** colon opens the path
expression and one closes it, with the folders and the file name forming a single path in between. Ending
the folder with its own colon (`root:/{folder}:/{name}:/content`) makes Graph read the file name as a
second path expression and reject the request, so uploads to the library root worked while uploads into a
subfolder failed. `SharePointUploadService.BuildUploadUrl` is the only place that builds this, and
`SharePointUploadUrlTests` pins both cases down.

When the configured library name matches no drive, the upload falls back to the first one rather than
failing. That is deliberate but silent-looking, so it logs a WARNING naming the libraries that do exist.

## SAP timeouts, and why a timed-out upload is never sent again

The deadline belongs to `HttpSapArchiveUploader`, not to `HttpClient`. It was a single hard-coded
`HttpClient.Timeout = 60s`, which is one value for every request and — because `SendAsync` runs with the
default `ResponseContentRead` — covered connecting, sending every byte, SAP's own archiving *and* reading
the answer, all in the same minute. Each request now carries its own `CancellationTokenSource` linked to
the operator's token, with `CancelAfter` from the connection.

- **Two deadlines, because they are two different waits.** `SapConnectionConfig.GetConnectTimeout()` (30 s)
  is for the CSRF round trip: a gateway that will not hand out a token in half a minute is unreachable,
  not slow. `GetUploadTimeout()` (300 s) has to fit a large colour scan over a slow link *plus* the
  ArchiveLink write behind it. One number cannot be right for both, and 60 was too short for the second.
  Both are editable in the SAP connection dialog, and both are named in the console on every upload —
  a limit that decides whether a document reaches SAP at all must not be one nobody can see.
- **Zero means the default**, the same migration rule as `RestrictBarcodeArea`: neither element is in a
  connection written before this, and taking the deserialized `0` at face value would make every existing
  installation give up the instant it asks SAP anything. `GetConnectTimeout`/`GetUploadTimeout` are the
  only things anything downstream asks; they also clamp, for hand-edited config files.
  Both dialogs build a fresh `SapConnectionConfig` on every save, so `EditProfileForm` copies the two
  values across the way it already does `EncryptedPassword` — a field it does not copy is silently reset.
- **A timeout is not retried, and that is the point.** A `TaskCanceledException` used to be treated as a
  dropped connection and the whole document was sent up to three times — measured: three complete uploads
  of a 2 MB document, then a message telling the operator the upload had failed. But a request that timed
  out was *received*, as far as anyone here knows; SAP may be archiving it at that moment. Those are up to
  three copies filed under one barcode, which afterwards is indistinguishable from scanning the stack
  three times — exactly what `NewDocumentOnlyOnValueChange` exists to prevent at the other end of the
  pipeline. The retry stays only for `HttpRequestException`, where the connection never carried anything.
- **A timeout is not a cancellation.** `TaskCanceledException` derives from `OperationCanceledException`,
  so `HttpClient`'s own expiry was caught by the handler meant for the operator pressing Cancel: a
  gateway that simply did not answer was reported as "upload cancelled". The uploader now catches
  `OperationCanceledException` twice — `when (ct.IsCancellationRequested)` rethrows, anything else is its
  own deadline — and `CsrfTokenFetchResult.TimedOut` carries the sign-in case back rather than letting it
  propagate. `UploadSapArchiveOperation.DescribeFailure` turns the two error codes into sentences that say
  the document may already be in SAP, instead of `HTTP  TaskCanceledException: … (transaction )`.
- **The console says which side of the transfer ran out of time**, because that is the whole diagnosis:
  still sending means the link is too slow for the document, sent and waiting means SAP is the slow part.
  `AttemptTrace` records the bytes handed over and the moment the last one went, and `DescribeTimeout`
  reads it. `SapUploadTimeoutTests` pins both directions.
- **`ScanMe.Sap` reports through `HttpSapArchiveUploader.DiagnosticLog`, an `Action<string>`**, because it
  targets netstandard2.0 and cannot reference `ScanConsole`. `SapArchivePostScanService`, the profile
  dialog's test upload and the connection dialog's test all hang `ScanConsole.Upload` on it. Before this
  the HTTP half of an upload was the one step of the scan chain that reported nothing at all — no
  document size, no sign-in time, no retry, no timeout — so a customer's timeout could not be traced to
  anything. Keep every new step in that class on the callback.

## Carrying profiles to another machine

`ProfileFileTransfer` writes profiles to a file and reads them back; "Import..." and "Export..." are in
the Profiles window, as buttons next to New/Edit/Delete and in the list's context menu. The clipboard
`ProfileTransfer` next to it only reaches another window of the same installation, which is no help when
the point is a second workstation.

- **The file is a profiles.xml.** Both directions go through `ProfileSerializer`, so an export can be
  opened and checked like the real thing, and a `profiles.xml` lifted straight out of AppData — including
  one written by an older version, which the serializer upgrades — imports as it stands.
- **A profile that crosses a machine boundary arrives without secrets.** `WithoutSecrets` clears the SAP
  password and the SharePoint client secret on the way **out and on the way in**, so the rule holds
  whichever file is opened. The SAP password is DPAPI-protected for one user on one machine, so
  elsewhere it is not merely secret but unusable — kept, it would make the password box on the other
  machine say a password is stored while every upload failed to decrypt it. The client secret is stored
  in plain text and would travel readable in a file someone mails to themselves.
- **The operator is told what is missing.** Both dialogs report what happened: the export names the file
  and says the two secrets are not in it (only when the profiles actually had one), and the import names
  the profiles that upload somewhere and therefore need a password or a client secret typed in before
  they can. A profile that silently cannot upload is the invisible failure this app exists to prevent.
- **Everything else travels, the scanner included.** A device id from another machine may well not exist
  there, and the profile then fails at scan time rather than asking — but the device is part of the
  profile, and on a rollout of identical hardware it is one less thing to set. `Device` is the field to
  clear if that trade ever turns out the wrong way round.
- **An import never overwrites.** Profiles are appended, and a name that is already taken is numbered
  (`Invoices (2)`) rather than duplicated, so importing the same file twice is visible instead of
  producing two rows nobody can tell apart. Locked is cleared — it says something about the
  administrator's profiles file on the machine the profile came from, not about the profile.
- **An imported profile becomes the default only when this machine has none.** A machine with no default
  asks which profile to scan with every time; one that has a default must not have it moved by an import.

### A stored SAP password shows as five dots

The password box in the profile dialog is prefilled with a five-character placeholder when the profile
has a password, so the box says on sight that one is set. It used to start empty whatever was stored,
which is indistinguishable from "no password", and a line of explanation under the field was the only
thing that said otherwise — that line and the parenthesis in the label are gone.

- **"Unchanged" is tracked, not read off the text.** `_sapPasswordUntouched` is set when the placeholder
  is put in and cleared by the box's first `TextChanged`. It cannot be derived from the content any
  more, and a sentinel string the operator could also type would be a trap.
- **What the box shows is what is saved.** Clearing it now removes the stored password, where an empty
  box used to mean "keep it" — which also meant there was no way to remove one at all.
- **The console says which of the three happened** when a profile with SAP upload is saved: kept,
  replaced, or cleared. A password that quietly went is otherwise the one change to that dialog nothing
  on screen records afterwards.
- The connection dialog under Settings still has the old empty-means-keep box; the two are independent.

## Barcode detection

`BarcodeDetector.Detect` decodes every page **twice** — once at full size and once on a copy scaled to
60% — and merges the results. This is not belt-and-braces: a real supplier invoice in the customer's
samples (`Examples_of_Barcoded_Paperwork.pdf`, page 2, Code 39 `C10108930`) yields nothing at all at
2550×3300 and decodes cleanly on the smaller copy, while other pages need the full resolution for their
narrow bars. Neither pass dominates the other, so don't turn one into a fallback for the other.

The merge scales the smaller pass's coordinates back up before sorting, because the merged list is in
page reading order and its first entry becomes the page's primary barcode — an appended result would
silently change which barcode a profile without a regex picks.

The failure is a property of the whole page, not of the barcode: cropping the barcode out of that page
makes it decode at full resolution, and clean synthetic pages of any size always decode. There is
therefore **no unit test that fails without the second pass** — the merge logic is covered in
`MultiBarcodeDetectionTests`, and the end-to-end behaviour was verified against the sample PDFs, which
live outside the repo (customer documents, not committed).

**Both passes read one shared luminance matrix**, built once by `GrayLuminanceSource.FromImage`. The
full-resolution pass, the tolerant Code 39 pass and the downscaled pass each used to build their own,
which is three walks over the same 26 MB; the downscaled one is now resampled from that matrix rather
than from a full-size RGB copy of the page. **There is no single-barcode retry after `DecodeMultiple`
finds nothing** — ZXing's multi-barcode reader starts by decoding the whole page exactly as the
single-barcode one does, so it was the same scan for the same answer, and over the customer's sample set
it never once found something the first call had missed.

## Throughput, and why a resize in the scan chain never goes back on GDI+

**GDI+ serializes every interpolated `Graphics.DrawImage` across the whole process.** Measured with each
thread holding its own source and destination bitmap: eight threads resize no faster than one, at every
size down to 128×128 — 48 KB, which fits in L1, so memory bandwidth cannot explain it. Two resizes sat in
the per-page chain (the barcode pass's 60% copy and the thumbnail), and while they did, no amount of
page-level parallelism could get past them: the barcode step scaled 1.8× over eight threads and the
thumbnail 1.0×.

Both now go through `BicubicResampler` — separable Catmull-Rom, banded over cores, in `NAPS2.Images`.
`ResizeTransform` itself is deliberately *not* changed: it is also the preview and the PDF export's
rasterization, and that is a blast radius this did not need.

- **The kernel widens by 1/scale when downsampling, and that is not decoration.** It is what averages
  away the print noise between the bars, which is the entire reason the second barcode pass exists. A box
  or bilinear filter loses barcodes on three of the customer's pages, one of which *only* the downscaled
  pass reads. Any change to the filter has to be re-verified on real paper.
- **It resamples in bands with a ring of horizontally filtered rows**, so the intermediate stays a few
  rows deep instead of the 83 MB a plain two-pass version needs for a 600 dpi page — which matters
  because several pages are now in flight at once. `BicubicResamplerTests` compares it byte for byte
  against a plainly written reference; an off-by-one in the ring draws a band-shaped stripe into a picture
  that still looks like the page.
- **The thumbnail is not pixel-identical to the GDI+ one** (RMSE 8.8–20.1 on the customer's pages): at a
  27× reduction GDI+ stops widening its kernel and undersamples where this does not. An image with alpha
  stays on the backend's own path, because resampling colour and alpha separately draws halos.

`PostProcessingPipeline` then spreads the per-page work over cores. Four things it decides on purpose:

- **Order is preserved and is not negotiable.** `TransformBlock` hands results on in the order it received
  them; out of order, a stack separates into the wrong documents and pages are archived under the wrong
  barcode. The page number is assigned on the driver's thread before anything is queued, because duplex
  front/back is derived from it.
- **How many pages are in flight is bounded by bytes, not by count.** A 300 dpi page is 26 MB and a 600
  dpi one 104 MB, so a fixed page count would mean a gigabyte at the high end. `Submit` blocks when the
  pipeline is full, so a feeder faster than the processing makes the scanner wait instead of filling
  memory.
- **A page is copied before it is queued.** The drivers disagree about who owns it once the callback
  returns — WIA and Twain's native transfer dispose it immediately, Twain's memory transfer and ESCL hand
  it over. Unifying that contract across four drivers, two of which can't be tested here, is what the
  copy buys its way out of.
- **Too few cores, or pages too big for the budget, and every page runs inline as before**, with no copy
  and no queue.

Measured on the customer's paperwork, Release build, i5-14400: 300 dpi 153 → 517 pages/min, 600 dpi 63 →
247. Held to two threads it is still 136 → 153 and 55 → 75, which is the check that mattered — the work
is spread rather than reduced, so a machine with nothing to spread it over had to be shown not to
regress. Total CPU time per page goes *up* by 66–88%; the application used 1.2 of 16 threads during a
scan and now uses 7 to 9. `docs/reviews/2026-12-01-release-1.2.0.0-working-notes.md` carries the full figures and the approaches that
were measured and rejected — a GPU, a cheaper downscale, storing pages as JPEG, holding grayscale as
8-bit, and ImageSharp.

**Every page says what it cost.** `RemotePostProcessor` logs its size and the time of each step, and says
when a page was detected as blank and dropped — which used to happen silently and looks exactly like a
sheet the feeder missed. That line is what makes the next report of slow scanning answerable with the
customer's own numbers.

## Progress reporting

`FluentProgressBar` is drawn, not themed: the native WinForms bar renders the Windows 7-era comctl32
block, which matches nothing else in the app. The geometry is WinUI 3's own — a 1px track, a 3px rounded
indicator in the user's accent colour — and the colours all come from `ColorScheme`, so it follows the
theme like everything else. `EtoPlatform.FormatProgressBar` states its height, because a drawn control
has no preferred size for the layout engine to ask for.

- **The native bar's own easing is gone, and so is the workaround for it.** `RenderStatus` used to nudge
  the value up and back down to force the comctl32 bar to catch up with what it had been told; the drawn
  one repaints from the value it was last set to and eases it itself. Don't reintroduce the nudge.
- **`Value` is clamped, not validated.** The native control throws when the value leaves the range, and
  an operation reporting 101% of an estimate must not take down the window it is reporting into.
- **`MaxProgress <= 1` means indeterminate.** `ImportOperation` sets `MaxProgress = 0` for a single file
  precisely because it has no page count yet, and that used to draw a determinate bar sitting at empty for
  the whole import — the "step that quietly does nothing" this app exists to make visible.
- The bar reads `ColorScheme` at paint time, never in its constructor: the config the scheme needs is
  attached in an Autofac build callback and only when there is an Eto platform, so a control that touched
  it while a form's fields were initializing would make construction order load-bearing (and would throw
  outright in tests). A bar on a tinted surface is told what it sits on through `SurfaceColor`.

### What a batch says while it is filed

After the last page left the scanner nothing answered "what is it doing, and how much is left?". Each
document had a progress notification of its own that came and went, the document list said "Working..."
for whichever one it was -- which is also what a hung upload says -- and every finished document left a
card behind.

- **A document names the step it is in.** `ScannedDocument.Activity` (`Writing`,
  `UploadingToSharePoint`, `UploadingToSap`) is set by `DocumentPipeline.EnsureFile` and
  `DocumentUploadService`, and `DocumentInspector.DescribeStatus` reads it for the list, the inspector
  and the canvas heading. **Display only**: nothing decides anything by it, which is why it is a second
  value and not more members of `DocumentStatus` that every guard would have to learn.
  `DocumentPipeline.Advance` clears it in its `finally`, so a failed write does not leave a document
  claiming to be written.
- **The upload service does not know the queue**, so it reports through
  `DocumentUploadService.ActivityChanged`, which the pipeline points at `DocumentQueue.NotifyChanged`.
- **One line over the document list says where the batch is**: "Document 4 of 16: uploading 4714.pdf to
  SAP ArchiveLink..." (`DocumentBatchStatus.Describe`, pure). The position is the working document's
  place in the queue. **A sentence, not a bar**: how long a document takes depends on its size and on
  the archive behind it, so a bar over the number of documents would promise an even pace it cannot
  keep; the step's own notification still shows the progress of the step. The line is given its text
  before it is shown (an empty label has no height), and while the identifier box has focus only the
  text follows -- showing or hiding the line is a layout pass.
- **One card for a run of documents, not one each.** `NotificationManager.ShowMerged` replaces the card
  of the same kind still on screen with one that counts: `PdfSavedNotification` ("16 PDF files saved.",
  linking to the folder rather than to an arbitrary last file) and `UploadedNotification`, which stops
  naming a target the moment the documents did not all go to the same one. Finding the earlier card and
  replacing it happen in one step on the UI thread, because documents finish on background threads.
  **Failures are never merged**: each is a document someone has to do something about.
- **A progress card for an operation that is already finished is dropped as it is shown**
  (`NotificationManager.Show`). The view hides itself from `Finished`, which had fired before the view
  existed, and in its constructor it has no manager to hide from yet -- so a local write quick enough to
  finish first left a "Saving ..." card on screen for good beside documents reading "Filed locally",
  one per document, until the corner buttons were pushed off the window. `ProgressNotificationTests` pins it.
- Nothing here is announced to a screen reader per step. Sixteen announcements for sixteen documents is
  noise; the arrival of a document and the outcome are what is announced.

### A share of the bar has to match a share of the time

Bytes handed to `Stream.WriteAsync` are bytes in the socket buffer, not bytes the target system has. The
SAP upload gave that 70 of its 100 points and the archiving behind it none: measured on a 3 MB document,
20% → 90% crossed in a **single millisecond** and the bar then stood at 90% for the remaining eight
seconds — 92% of the wait at one unchanging number, which is what a hung upload looks like. Sending is now
20 → 45 (`HttpSapArchiveUploader.SentPercent`), and `UploadSapArchiveOperation` carries the rest.

- **`WaitingForSap` is reported when the last byte goes out, not when the answer comes back.** It used to
  be reported after `SendAsync` returned — by which time SAP has answered and there is no wait left to
  tell anyone about, so the status line never said "waiting" while anyone was waiting. It comes from
  `ProgressByteArrayContent`'s completion callback now, which also fires for an empty document.
- **The wait is eased, never faked to the end.** No progress exists to report, so none is invented: the
  bar approaches 95 asymptotically (`1 - e^(-t/25s)`) and never arrives, and `Math.Max` against the
  current value keeps it monotonic whatever else moves it. Only a finished upload shows 100.
- **The seconds in the status line are the honest part.** A bar that moves is a guess; "Waiting for SAP to
  archive scan.pdf (24 s)" is the actual answer to "is this still going?". `SapWaitingForArchive` takes
  the count as `{1}`.
- The crawl is a `System.Threading.Timer` in the operation, not in the uploader — `ScanMe.Sap` is
  netstandard2.0 and has no business ticking. Everything touching `Status` goes through `_statusLock`,
  because the tick runs on the pool while the upload thread reports inline.

## Icons and theming

The icons come from [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) (MIT)
and are **generated, not hand-placed**. `tools/icons/icon-map.tsv` maps each ScanMe icon name to a
Fluent one; `tools/icons/Generate-Icons.ps1` fetches the SVGs and renders them into `NAPS2.Lib/Icons`.
To change an icon, edit the mapping and re-run the script — don't drop a PNG in by hand, it will be
overwritten on the next run.

```bash
pwsh tools/icons/Generate-Icons.ps1
```

- **The script only writes names that already have an `Icons.resx` entry**, so it cannot create an
  icon nothing looks up. Adding a new icon therefore means adding the resx entry (and the
  `Icons.Designer.cs` property) first. The naming convention is `foo_small` → `Icons\foo-small.png`
  at 16px, `foo` → `Icons\foo.png` at 32px, `foo_hires` → `Icons\foo-hires.png` at 64px, and
  `foo_96` → `Icons\foo_96.png` at 96px (note the underscore — that is the existing convention for
  the oversized variants, which `DefaultIconProvider` serves when asked for `foo_48`).
- **The left column of the mapping is always the *base* name**, never a variant: the generator
  derives the variants from it and writes the ones that have a resx entry. An exact variant name on
  the left is an override for that one size, which is how `arrow_up` can be the upload arrow at 32px
  and a plain up arrow at 16px.
- **`name:filled` selects Fluent's filled style**, a bare name the regular one. Fluent draws state
  with the filled style, which is why the notification severity icons use it — at 16px a filled disc
  reads as a status badge where an outline reads as another button.
- **The generated PNGs must declare 192 dpi**, which the script does explicitly. This is not
  metadata hygiene: `ToolStripDoubleButton` (the stacked *Move up/Move down* and *Settings/About*
  buttons) paints with `Graphics.DrawImage(image, Point)`, the overload that sizes an image by its
  *physical* size — `graphicsDpi / imageDpi`. A 96 dpi icon draws at double size there on a 192 dpi
  screen while the label is still offset by the pixel width, so the text lands on top of the glyph.
  The rest of NAPS2's icons have always been 192 dpi; the generated ones match them.
  `ToolStripDoubleButton` now calls `SetResolution` on the bitmap to match the surface before painting,
  because the overload cuts both ways: it *halves* a 192 dpi icon on a 96 dpi screen, which is why
  Settings and About came out shrunken at 100% scaling and looked right at 200%. Matching the resolution
  makes the draw 1:1 in pixels at any scaling and covers the disabled path too, which has no size
  overload to use instead.
- **Icons are stored as black glyphs and tinted at load time** by `DefaultIconProvider`, which is
  what makes dark mode work. The exclusion list there (brand logos, `scanner_*`, `favicon`) mirrors
  the one at the top of `icon-map.tsv` — an icon that is regenerated is monochrome and belongs in
  neither list. `exclamation` is tinted with the caution colour rather than the text colour, because
  it only ever means an error state and would otherwise lose the signal the old coloured icon had.
- **`ColorScheme` is the only place a colour is chosen.** See **Leonardo** below for where its values
  come from; only the status colours (Fluent's InfoBar palette) are still constants in the file.
- `FluentToolStripRenderer` draws the toolbars and menus; `DwmWindowStyle` opts windows into rounded
  corners and the dark title bar. Both attributes are Windows 11 only and fail silently on Windows
  10, which the app still targets (`net9.0-windows10.0.17763.0`).

## Leonardo

ScanMe follows Leonardo, up in blue's design language. Its Windows packages (`UpInBlue.Leonardo.WinUI`,
`.Wpf`) are XAML resources, and a shell rewrite to WinUI or WPF is not planned, so ScanMe takes the
values and leaves the controls: `docs/reviews/2026-11-23-scanme-desktop.md` is the review this came out
of, with the findings that are still open.

- **The values are generated, not typed.** `tools/leonardo/leonardo.tokens.json` (Leonardo 0.1.1) ->
  `pwsh tools/leonardo/Generate-Tokens.ps1` -> `NAPS2.Lib/EtoForms/LeonardoTokens.g.cs`. Only what the
  Windows outputs carry is written; status colours are web-only in Leonardo and stay Fluent's here. To
  update Leonardo, replace the JSON and re-run -- never edit the .g.cs.
- **Brand blue is the accent, not the user's Windows accent.** Far blue on dark ground, with depth blue
  text on it (`AccentForegroundColor`). Neutrals are Leonardo's slightly blue ones; the canvas is
  `surfaceAlt`, one step back from the `surface` chrome.
- **A Windows contrast theme overrides all of it.** `IDarkModeProvider.IsHighContrastEnabled` (WinForms:
  `SystemInformation.HighContrast`, re-read on `UserPreferenceChanged`) makes every `ColorScheme`
  property return an Eto `SystemColors` value. Before this, no code path looked at contrast themes and
  every drawn surface kept its own palette -- unreadable for exactly the people who chose the theme.
  `Pick` takes the system colour as a `Func` on purpose: `SystemColors` needs a running Eto platform,
  and tests build a `ColorScheme` over a stub provider. Not checked on screen: switching Windows into a
  contrast theme is a system setting, which an agent may not change.
- **Spacing is Leonardo's grid.** `LayoutController` defaults are `space.l` root padding, `space.s`
  between controls and `space.xs` label-to-control; panels use `space.l` horizontally. Use
  `LeonardoTokens.Space.*` for anything new rather than a number.
- **Type roles: `C.Section` (20 epx, panel headings), `C.BodyStrong`, `C.Meta` (12 epx, tertiary
  colour).** Body text stays the Windows message font (9 pt) rather than Leonardo's 14 epx: dialogs here
  were laid out for it, some at fixed widths, and German labels clip first. That is a recorded
  exception, not an oversight.
- **Green is not a permanent state.** A finished document is drawn neutral with its check mark
  (`DocumentInspector.SeverityOf(Done)` is `Neutral`); the notification that it was filed is the brief
  green. Status is a shape everywhere -- the canvas headings draw the status icon, not a coloured dot.
- **The toolbar is ordered by the work** (`DesktopForm.CreateToolbarsAndMenus`): Scan, Import | Upload
  documents, Save PDF | Image, Rotate, Move, Reorder, Document | Delete, Clear, then "More" (Save
  images, Email PDF, Print, OCR, Console) and an icon-only Settings. Profiles moved into the Scan menu,
  Language and About into the settings dialog. Every command keeps its shortcut and `HiddenButtons`
  flag. Save images and Email PDF are submenus of "More", so `ShowToolbarMenu` opens them there
  (`GetSubMenuType`) -- otherwise `SaveButtonDefaultAction.AlwaysPrompt` silently did nothing for them.
- **A disabled command says why.** `ActionCommand.Hint` becomes the toolbar item's tooltip;
  `ShowItemToolTips` is on with `AutoToolTip` off per item, so labelled buttons don't repeat their label.
- Icon-only controls need `EtoPlatform.SetAccessibleName` -- Eto has no API for it, and a button with
  no text is otherwise announced as nothing.

### Document motion

Three of Leonardo's motions, played by the document list and the canvas headings together:
**Arrive** (a new document gets a short accent bar for `motion.arrive.hold`, which then fades, and a
screen reader hears "New document: ..."), the brief **green of a filing** (the check mark of a document
that has just finished is green for the hold, then turns neutral), and **Leave** (a removed document's
row fades out in `motion.duration.short` instead of vanishing). `DocumentMotion` decides all of it;
`DocumentMotionTests` pins it with a hand-driven clock and ticker.

- **One instance per window, owned by the document panel**, and the canvas reads the same one
  (`IListView.SetSectionMotion`), so a marker fades on both at the same moment. What is in the queue when
  the window opens is the baseline, not news: a language change rebuilds the window, and every document
  lighting up afterwards would be motion at launch, which Leonardo forbids.
- **Nothing is animated while nothing changes.** The 60 Hz timer only runs while something is in motion,
  and `Frame` is only raised while a value is actually moving -- not during the two-second hold. A frame
  repaints the heading bands (`WinFormsListView.InvalidateSections`), not the thumbnails under them.
  There is no GPU path and none is needed: WinForms draws with GDI+ on the CPU, and what moves is a
  3 px bar and a 16 px icon. Direct2D or DirectComposition would mean interop for nothing measurable.
- **"Animation effects" off in Windows** (`EtoPlatform.AnimationsEnabled`, `SPI_GETCLIENTAREAANIMATION`,
  read every frame) turns every transition into the `motion.duration.fade` crossfade. The bar and the
  green still appear: they carry meaning, not movement.
- **A click in the document list ends everything** (`SkipToEnd`) -- motion never stands between the
  operator and the next thing they do.
- **The list's bar lives in the grid's row header**, narrowed to the bar plus a gap
  (`EtoPlatform.SetRowMarker`). Eto's `ImageTextCell` draws its image into a fixed square at the cell's
  left edge whatever the cell padding says, so a bar composed into the icon came out squeezed to half
  its size, and one painted over the row landed on the icon. The header's own drawing is replaced by
  the grid background in `CellPainting`.
- **A leaving row is a ghost**: the panel keeps the removed document's `DocumentRow` where it was until
  it has faded, then rebuilds the list without it. Because of that, the list maps a selected row to its
  document **by id, never by index** -- `RowIndexOf`, and `ListSelectionChanged` reads `_rows[i].Id`.
  A ghost is not selectable. The canvas has no Leave: its items are a native list view, whose items
  cannot be animated without drawing copies of them over the drag-and-drop code.
- **Checked on screen with the fake scanner** (see the UI-verification notes): four one-page documents
  arrive with bars in both places, turn green when filed and neutral after the hold, and "Remove
  finished" fades them out.

## The Eto layout engine — three things that will bite you

The layout system in `NAPS2.Lib/EtoForms/Layout` is custom: `LayoutElement`s are measured and placed by
`LayoutController`, not by Eto's own containers. Three consequences, each of which cost a round of
"why is nothing showing":

- **`Control.Visible = false` does not stick.** The engine re-shows controls as it lays them out. To
  hide something, wrap it in `L.Column(x).Visible(vis)` with a `LayoutVisibility` and toggle that.
- **A label does not wrap on its own.** `DynamicWrap(width)` only sets the width it is *measured* at;
  without a `MaxWidth` as well it is laid out at its full natural width and runs off the edge of the
  panel. Long sentences need both, and `C.Secondary` never wraps at all -- it is `C.NoWrap` with a
  colour, so an explanatory line built with it is a line that will be cut off.
- **A label that starts empty has no height, and setting its text later doesn't give it any** until the
  layout is redone. Give warning labels their text up front and toggle their visibility, or call
  `LayoutController.Invalidate()` after changing the text.
- **Controls paint their own background.** On a tinted surface (a status card, a coloured panel) every
  label shows as a pale box unless its `BackgroundColor` is set to match — see `DocumentCardView`, which
  keeps a list of the controls it has to repaint when the card's severity changes.

A nested layout element also has to ask for its space: `LayoutRightPanel` sets `Scale = true` in its
constructor because, unlike `LayoutLeftPanel` at the root of a window, it sits inside a row and would
otherwise take only its natural width.

- **Controls are removed from the container they were added to**, which is not always the window's own:
  anything inside a scrollable or a tab page belongs to that page's container. `LayoutControl` records it
  in `MaterializedContainer` and `LayoutController.RemoveControls` uses that. Removing from the root
  instead is a silent no-op, and a panel whose contents change -- the document inspector switching
  between documents with different numbers of barcodes -- then keeps every control it has ever shown,
  drawn on top of the new ones. **Changing a `LayoutColumn`'s children is not enough on its own: nothing
  leaves the screen until a layout pass runs, so call `LayoutController.Invalidate()` afterwards.**

- **Anything that reacts to a control's value has to leave the focus alone while it is being typed in.**
  Setting a radio button's `Checked`, replacing a row in a `GridView`, or re-running the layout all move
  the caret out of the box -- and since a `TextChanged` handler runs on every keystroke, the effect is
  that exactly one character can be typed before the field loses focus. `DocumentInspector` exposes
  `IsEditingIdentifier` for this, and defers that work to `LostFocus`.

- **`AttachDpiDependency` subscribes; it belongs in a constructor, never in a method that runs again.**
  Each call adds a `DpiChangedAfterParent` handler that is only removed when the control's handle is
  destroyed, so calling it from a refresh method leaks one subscription per call. `DocumentInspector` had
  it inside `Refresh`, which runs on every keystroke in the identifier box *and* on every queue change.
  Attach once, keep the scale in a field, and repaint from that.
- **In a right-to-left window, removing a control recreates its handle -- outside any form.** Its
  inherited `RightToLeft` changes on the way out, and WinForms rebuilds the handle for that with no
  parent, which fires the handle-created half of `AttachDpiDependency`. `FindForm()` is null at that
  moment, and asking it for the scale killed the app the first time the layout took a drawn control
  out in Hebrew (twice: once after a 1000-page scan, once laying out the recovery prompt). The callback
  is now skipped while the control is in no form; going back into a window recreates the handle once
  more.

A `GridView` does not inherit the theme: its background comes out black on the Fluent surface unless
`BackgroundColor` is set, and its cell images are bitmaps, so they need the real DPI scale rather than
`1f`. `&` in a label is an accelerator prefix and eats the following character -- "Documents & barcodes"
renders as "Documents _barcodes".

`L.Tabs(...)` follows `LayoutScrollable`: each page owns a container from
`EtoPlatform.Current.CreateContainer()` and its content is laid out into that. **Every page is laid out,
not only the selected one** — switching tabs doesn't go through the layout system, so a page sized only
when it became visible would come up empty the first time it is opened.

## Localization

All user-visible strings go through `NAPS2.Lib/Lang/Resources/UiStrings.resx`, with a German translation
in `UiStrings.de.resx` and a hand-maintained property in `UiStrings.Designer.cs`. There is no separate
German/English switch in code — an earlier `SapUi` class did that and was removed.

Coverage is currently complete: every key in `UiStrings.resx` has a German counterpart. Keep it that way
when adding strings.

Note that **Debug builds only compile the fr/he/pt-BR satellite assemblies** (see the `EmbeddedResource
Remove`/`Include` block in `NAPS2.Lib.csproj`). German only appears in Release builds — a Debug build
showing English is not a bug.

**The product name is not a localizable string.** It lives in `AppBranding.Name`, and window titles are
built with `AppBranding.WindowTitle`. The title used to come from `UiStrings.Naps2TitleFormat`, whose
neutral value the rebranding fixed — but the key exists in about forty inherited translation files, every
one of which still reads `NAPS2 - {0}`, so the window came up branded NAPS2 for anyone not running in
English. It looked intermittent because German only ships in Release builds. Anything that names the app
to the operator must not go through the resources, or the next translation refresh from upstream rebrands
it again.

## Building the solution

`ScanMe.sln` builds clean in `Debug|Any CPU` and `Release|Any CPU`, which is what Visual Studio picks on
its own. Keep it that way: a solution whose default configuration does not build is one where a real
compile error is indistinguishable from the usual noise, and the one that hid here for a while was a
`DesktopForm` constructor the Gtk subclass had never been updated for.

- **The three Mac projects are excluded from `Debug|*` and `Release|*`** — their `Build.0` lines are
  gone, their `ActiveCfg` lines are not, exactly as upstream already did it for `Debug-Windows|Any CPU`.
  They need the `macos` workload, which no Windows machine here has, so building them fails with
  NETSDK1147 before anything else gets a chance to report. `Debug-Mac` and `Release-Mac` still build
  them, so nothing is lost for anyone actually on a Mac, and **`Release-Msi` still builds them too** —
  which is why `build msi` is still the wrong thing to run on Windows.
- **`NAPS2.Sdk.Worker.Win32` is excluded from `Release|Any CPU`** for the same reason it was already
  excluded from `Debug|Any CPU`: it packs a NuGet package out of `NAPS2.Sdk.Worker.Build`'s *publish*
  output, which a plain build never produces. It belongs to the `Sdk` configuration, where that publish
  happens.
- **`NAPS2.Sdk` still targets `net462`, so `Math.Clamp` is not available in it.** Nor is anything else
  added to `System.Math` after .NET Framework. Use `NumberExtensions.Clamp` (`value.Clamp(min, max)`) —
  it is a global using in the Sdk and is what the rest of the codebase uses anyway. The trap is that
  `dotnet run --project NAPS2.Tools -- pkg msi` builds only the net9 apps and so **passes**: a `net462`
  break shows up in Visual Studio and nowhere near the release path. `NAPS2.Internals` and
  `NAPS2.Images` target it too; `NAPS2.Lib` is net9 only, so the same call is fine there.
- **A vulnerable package warns on the build, transitive ones included.** `Directory.Build.props` sets
  `NuGetAuditMode=all`; the default audits only the references written in a csproj, which is how a
  high-severity advisory three levels under `NuGet.Protocol` sat in the tree while the build reported
  the one on `SSH.NET` next to it. Nothing warns today, so a NU19xx line is new and worth acting on
  rather than noise to scroll past — which is the same reason the solution has to build clean at all.
  The one pin this produced, `System.Formats.Asn1` in `NAPS2.Tools`, carries a comment saying when it
  can go: `NuGet.Protocol` 7.x is the first whose `NuGet.Packaging` drops the chain that needs it.
- **The audit has the same blind spot the build has, and it is permanent on Windows.** The three Mac
  projects cannot be restored without the `macos` workload, so nothing audits them here — and
  `NAPS2.Sdk.Worker.Win32`, being excluded from `Debug|*` and `Release|*`, is not restored by a
  solution build either, though `dotnet list NAPS2.Sdk.Worker.Win32 package --vulnerable
  --include-transitive` reaches it on its own. A clean build is therefore a statement about what was
  restored, not about the repository. Checked by hand on 2026-09-17, every project one at a time: all
  30 that restore are clean, and the only packages the Mac projects do not share with them —
  `Eto.Platform.macOS` and `Eto.Platform.Mac64` — have no advisories against them.

---

## Versioning and release

- The single source of truth for the version is `NAPS2.Setup/targets/VersionTargets.targets`.
- The MSI is built with the `NAPS2.Tools` CLI (`dotnet run --project NAPS2.Tools -- pkg msi`), which
  needs WiX Toolset v3.14. Output lands in `NAPS2.Setup/publish/<version>/` and is named
  `ScanMe-<version>-<platform>.msi` — the `naps2-` prefix comes from `ProjectHelper.GetPackagePath`, which
  every packager and verifier routes through, so change it there and nowhere else.
- `pkg msi` publishes NAPS2.App.WinForms, NAPS2.App.Console and NAPS2.App.Worker itself, so it is all you
  need. Do **not** run `build msi` first on Windows: it runs `dotnet build -c Release-Msi` over the whole
  solution, which pulls in NAPS2.App.Mac and fails with NETSDK1147 unless the `macos` workload is
  installed. `Debug` and `Release` no longer do — see **Building the solution** above.
- **Every component GUID in `setup.template.wxs` is ScanMe's own, and must stay that way.** They were
  inherited unchanged from upstream NAPS2, and Windows Installer reference-counts components by GUID
  *across products*: on a machine that had NAPS2 installed, the shortcut component was already registered
  against NAPS2's Start menu folder, so installing ScanMe found it present and created no Start menu
  entry at all. Never copy a GUID from upstream when adding a component — generate one.
- **The shortcut component's key path has to stay under HKCU, and its key has to be ScanMe's own.** ICE38
  and ICE43 treat `ProgramMenuFolder` as user-profile data and fail the build outright for a component
  that keeps a non-advertised shortcut there with a per-machine key path — so HKLM is not an option, even
  though this is a perMachine install. The key was `HKCU\Software\Microsoft\NAPS2`; it is
  `HKCU\Software\ScanMe` now, because sharing that with NAPS2 as well is part of what made the component
  indistinguishable from NAPS2's.
- The MSI's registry component and the Inno script must agree on the ProgID. Both register `ScanMe` in the
  `OpenWithProgids` lists, so `HKCR\ScanMe\shell\open\command` is where the open command belongs — it sat
  under `HKCR\NAPS2`, which put ScanMe in Explorer's "Open with" list with nothing behind it.

## Tests

The document pipeline's own coverage: `DocumentPipelineTests` (splitting and writing),
`DocumentPipelineUploadTests` (the hand-off to the archive and everything that must not happen),
`DocumentPageTrackerTests` (what editing pages in the window does to the document that will be archived),
`DocumentSectionBuilderTests` (which pages the canvas draws under which heading),
`ImageListDifferTests` (which pages the canvas *holds*, as against the ones the image list has -- the
list the headings are worked out over),
`DocumentPageAssignmentTests` (where a page belongs after it has been dragged somewhere else) and
`FinishedDocumentGuardTests` (what the window refuses to do to an archived document),
`DocumentEditorTests` (splitting a document and merging one back), `DocumentMotionTests` (which event
starts which animation, and that nothing already there when a window opens is announced as new),
`DocumentWorkflowMigrationTests` (reading old profiles), `BarcodeDetectionPlanTests` (whether to decode
at all) and `PhantomBarcodeTests` (what a noisy page yields).

`LaneLayoutTests` (where everything is in the lanes view and what a point means -- above all the drop
position -- plus wrapped rows and the scroll thumb), `PageCanvasGeometryTests` (how big a page is drawn and
what its number says, in either view) and `DocumentLanesConfigTests` (the administrator lock).

`ProfileFileTransferTests` covers what an exported profile takes to another machine and what it must
never take -- both secrets, in both directions, including out of a file that still holds one.

The throughput work's own: `BicubicResamplerTests` (that the banding the resampler uses to spread work
over cores does not change a single output byte, compared against a plainly written reference, and that
it does not shift brightness) and `PostProcessingPipelineTests` (that pages are handed on in scan order
under deliberately scrambled processing times, that a page survives a driver which disposes it the moment
the callback returns, that a dropped blank page does not reorder the rest, that a failed page throws its
own exception rather than a wrapped one, and that no more pages are held at once than the bound allows).
**Both force the parallel path rather than letting the machine's cores decide it** -- on a two-core agent
every one of those properties holds trivially, and the suite would report a pipeline it never ran as
correct. What no test in the repo can cover is whether a change to `BarcodeDetector` still reads the same
values off real paper; that needs the customer's sample PDFs, which are not committed.

The SAP upload's own: `SapUploadTimeoutTests` (what a slow SAP costs, and that a timed-out document is
not sent again), `SapConnectionTimeoutSettingsTests` (reading the deadlines out of an old connection),
`SapUploadProgressTests` (what the uploader reports) and `SapUploadOperationProgressTests` (what the
progress window shows while SAP archives). The timeout tests wait real deadlines out, so they take about
half a minute between them — that is the shortest a connection will accept, and it is deliberate.

`dotnet test NAPS2.Lib.Tests` currently has 5 pre-existing failures unrelated to ScanMe changes
(`Naps2ConfigTests`, `CommandLineIntegrationTests.ScanPdfSettings_*`,
`DesktopControllerTests.Initialize_IfRun30DaysAgo_ShowsDonatePrompt`). `dotnet test NAPS2.Sdk.Tests`
likewise fails `PageSizeTests.InchesToString` and `PageSizeTests.CentimetresToString` on a German
locale, because they assume a `.` decimal separator. Compare against `master` before assuming a failure
is yours.

`NAPS2.Sdk.Tests.Remoting.*` (`ScanServerTests`, `TlsScanServerTests`, `FallbackScanServerTests`) is
**flaky**: it starts real servers and does mDNS discovery, and a different two or three of them fail on
each run, on `master` as well. Don't chase one of these unless it fails reproducibly.

A test fake that stands in for an HTTP transport has to drain `request.Content`
(`await request.Content.CopyToAsync(Stream.Null)`). Upload progress comes out of
`HttpContent.SerializeToStreamAsync`, which a handler that answers without reading the body never calls —
so the streaming looks untested and reports one event instead of many.
