# How to read placement history

Suppose one plugin raises a barrel and another restores the old height. The winning height tells
you where the check put the barrel. The height alone says nothing about whether it intersects
a shelf or which author meant to move it.

* **Findings** lists the physical problem when the detector has evidence for it. For example,
  two intersections with different shelves are two problems. Losing both the height and the scale
  of the barrel adds no warning. A missing mesh or a different base can still be an independent issue.
* **Record details** keeps the earlier and winning values, plugin names, reference and source.
  A link on a physical finding needs matching setup, state, ordered plugin hashes, reference and
  winning party. A missing link leaves the measurement intact. The last plugin to change a
  transform need not have created the problem. Use the detector's comparison with the previous
  setup for any claim about what introduced it.
* **Physical coverage** lists measured populations, exclusions and gaps. A pair with an explicit
  separated result is different from one for which the mesh was unreadable. An empty result with
  no population evidence has unknown coverage. Out of scope means the detector set subjects aside.
  A skipped check did not run. A refused result failed validation. Incomplete coverage can contain
  both real findings and unmeasured subjects. The check selection and report mode still apply.

For overlap and support, a turn of more than 0.0001 radians on any axis or a scale change
greater than 0.001 can change which plugin supplied the pose. The probes compare angles
modulo a full turn. For example, a record that writes 270° in place of −90° leaves that
axis unchanged. The underlying values stay available in record details.

## Reopening evidence

Open a copy of the verified bundle. The desktop reads its receipts and conflict files and applies
the current rule in memory. Earlier files used a field label or the field component of the
alternative key. In the older untyped comparison format, Placement, its qualified position and
rotation paths, Scale and XSCL identify placed transforms. Bare Position or Rotation needs a
placed record type. An explicit unrelated type or a different property stays eligible.
An old results file can retain historical patch categories even after the list excludes transforms.
Use the source file for those historical values. Re-run the relevant physical checks to assess an
old scan that lacked geometry or predated rotation and scale detection.

## Implementation

[record-reporting.json](../data/record-reporting.json) is embedded in the engine. It classifies
a lost edit using the record type, field and every supplied path. The comparison scope, ownership
rule, raw rows and repair inputs stay separate. A match with any readable supplying master makes
a carry. Without a match, ownership requires sufficient evidence against every supplying master.
A carry can still override another edit. Neither that decision nor the availability of a record row
controls admission to the physical probes.

The overlap and contact probes retain changes to shape in their own placement histories. The
position census keeps its existing distance rule. A turn or resize can remove support at an
unchanged position, so the contact check measures the old and new support in that case too.
Its ordinary before and after conditions still apply. These are static geometry tests. They
cannot establish what happens to a moving object in a running game.
