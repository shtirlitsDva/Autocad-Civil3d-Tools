# SAGPROFILE

SAGPROFILE belongs to IntersectUtilities and is registered on the existing Intersect command class. Load IntersectUtilities through its normal loader, then run SAGPROFILE.

1. Enter a positive sag/fillet radius. The default is remembered for the current loaded session.
2. Select one open lightweight profile polyline in WCS XY.
3. Pick crossing circle/arc/closed-rectangle outlines inside their parent blocks. Nested selection does not require exploding the block.
4. Continue picking guides using the same profile and radius.
5. U restores the last crossing while the command is active. Enter/Esc finishes and keeps completed crossings.

Clicking an inner circle finds the largest concentric circle within the same containing block. Other crossings in that parent block are ignored. Parent insertion transforms, including nested scaling and rotation, are applied. A rectangular polyline or a connected four-line rectangle uses its centre-to-farthest-vertex enclosing circle.

The crossing station comes from the guide centre's X coordinate. The lower guide contact and sag rotate about that centre by the local profile angle. The central sag and both tangent side fillets share the entered radius. Original geometry beyond the retained outer straight anchors is preserved, along with the original profile identity, properties and width. Intervening ordinary grade-change curves are removed, and those straights may extend toward the crossing to meet the new sag. Impossible fits and overlaps with recognised earlier sags are skipped.

The static radius is reset by Intersect.Terminate() during plugin teardown. AutoCAD's normal UNDO after the command ends applies to the whole command; U at the guide prompt undoes a single crossing.

## Crash correction, 2026-11-17

The crash dump acad.exe.4160.dmp confirms repeated Sagging.V.ToString / PrintMembers frames. The generated record formatter recursively formatted vector-valued helper properties. The dump identifies Acd.Mcp.Ui.ContextInspectorViewModel.SafeToString as the trigger while displaying a Guide variable in the MCP inspector.

The vector operations are now methods, rather than self-returning public properties. Explicit coordinate-only ToString formatting is bounded. Regression checks cover vector, vertex, guide and plan formatting, plus JSON serialization.

The previous standalone SagProfileCommand DLL copies in the Playground prototype were renamed with .obsolete suffixes. Use the IntersectUtilities command.

## Verification

- IntersectUtilities builds with VS 2022 MSBuild.
- 13 targeted geometry tests pass, including the exact formatting regression and 1,000 randomized sloped crossings.
- Before the formatting correction, native checks verified the real 008_PV crossing: its inner radius 0.02 resolves to its outer clearance radius 0.21, ignoring other crossings.
- Native temporary-database checks verified two-level transformed guides, unrelated larger circles, three tangent radius-100 arc segments, preservation of profile identity/metadata/width, undo restoration and four-line rectangles.
- Native geometry was not changed by the formatting correction.
- The corrected build was subsequently reloaded and used interactively; see the later verification sections.


## Interactive refresh optimization, 2026-11-17

SAGPROFILE formerly called Editor.Regen after every insertion and U undo. Profiling in Længdeprofiler_7.24.9.dwg measured guide lookup at 0.51–1.09 ms and one full drawing regeneration at 29,409.59 ms.

Insertion and undo now mark the edited polyline's graphics as modified, queue transaction graphics, commit, then FlushGraphics and UpdateScreen. They no longer regenerate the whole drawing. Geometry and guide-selection rules are unchanged.

After rebuilding and reloading IntersectUtilities, individual targeted-refresh calls measured 1.87 ms initially and 0.18, 0.014 and 0.004 ms subsequently. These measurements cover lookup and graphics refresh; end-to-end interactive insertion was not timed. All 13 targeted tests passed and the build completed with zero errors. Profiling did not change drawing entities. The current session radius 5.2 was restored after reload.

API references:
- [Autodesk: update the geometry in the document window](https://help.autodesk.com/cloudhelp/2015/HUN/AutoCAD-NET/files/GUID-4271D259-52E6-42B2-8F2B-7219186CE115.htm)
- [Autodesk: queue transaction graphics](https://help.autodesk.com/cloudhelp/2022/ENU/OARX-ManagedRefGuide/files/OARX-ManagedRefGuide-Autodesk_AutoCAD_DatabaseServices_TransactionManager_QueueForGraphicsFlush.html)
- [Autodesk: mark entity graphics modified](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-ManagedRefGuide/files/OARX-ManagedRefGuide-Autodesk_AutoCAD_DatabaseServices_Entity_RecordGraphicsModified__MarshalAsUnmanagedType_U1__bool.html)


## Outward search across grade-change curves, 2026-11-17

Each side walks outward from the guide crossing, skipping ordinary arc segments and testing successive straight segments until its equal-radius tangent fillet fits. The first valid segment in each direction is used. A straight may extend toward the crossing after an intervening bend is removed; its outer anchor stays fixed. Ordinary edges and arcs between the retained outer straights are replaced.

The guide centre is still projected vertically to the input profile. A crossing on an ordinary circular segment now uses the exact circle intersection and its tangent. At a vertex, the incoming/outgoing tangent-angle bisector is used.

Existing sag protection recognises three consecutive tangent arcs with equal radii and clockwise / counterclockwise / clockwise curvature in increasing-X order. These arcs form a search boundary. Any matching assembly is protected, including equivalent manually created geometry. If either side reaches the profile end or a protected sag without a fit, the input is left unchanged.

Verification:
- All 34 targeted tests passed, including the existing 1,000 randomized sloped cases.
- New cases cover short edges between smooth grade-change arcs, several intervening arcs/edges, one-sided extension, clockwise/CCW crossings and arc endpoints, reverse direction, large drawing coordinates, width interpolation, preservation of curves outside the new joins and protection of earlier sags.
- Native Civil 3D checks on a temporary in-memory database verified several intervening bends and a crossing on a clockwise arc. The native result has three tangent radius-20 arcs and keeps the polyline identity, extension dictionary, colour and width. Undo restores the original vertices and bulges.
- No active drawing entities were changed by these checks.
- IntersectUtilities was rebuilt successfully and reloaded; the remembered radius was retained.
- Per-sag full drawing regeneration remains removed.

## Straight extension into a removed grade bend, 2026-11-17

The outward search previously required a tangent point to lie within the candidate straight's original finite length. That rejected cases where the manual solution removes the old grade curve and extends its adjacent straight into the vacated gap.

Candidate straights can now extend inward toward the crossing. Extension past the far outer endpoint is still rejected, and recognised earlier sags remain protected. Width interpolation is clamped to the original straight's endpoints. A tapered straight retains its original taper endpoint and continues with that endpoint width.

Verification:
- All 41 targeted tests pass, including the prior randomized cases, both extension directions, radii 5 and 5.2, a comparison with the user's manual result, and preservation of tapered widths.
- The removed radius-52 bend was reconstructed between unchanged neighbouring grades read from profile 2EA815; its original pre-edit geometry was no longer available.
- Native Civil 3D checks used a temporary in-memory database containing that reconstruction and the rest of the manual profile. Both radii produced three tangent arcs and preserved the profile identity, extension dictionary, colour and width. Undo restored all reconstructed vertices and bulges exactly.
- The radius-5.2 result matched all 31 manual-result vertices within 0.000001 drawing units (maximum difference approximately 0.0000000632).
- IntersectUtilities built successfully and was reloaded with the remembered radius 5.2 retained. No active drawing entities were changed.
- Per-sag full drawing regeneration remains removed.