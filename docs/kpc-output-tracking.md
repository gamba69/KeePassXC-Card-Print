# Print output tracking (12.7.18)

The existing local optimistic writer is used, with its documented race and
local NTFS limitations. Opening/preview and calibration do not create a print
result. A successful interactive vault open transfers ownership of the
composite key (not the password string) to the print-tracking session; ordinary
read-only reader callers do not retain it. The session disposes its key when
closed, after an in-flight operation releases it. This permits password-based
writes without a password prompt after every job. Hardware factors may still
require a device response; unavailable factors defer the commit.

Before output the session writes a DPAPI-protected Reserved slot. Archive DATA
output first requires persisted identities matching the immutable plan. A
cancel before output restores the previous slot, or removes an empty reservation.
PDF and raster exports are recorded after successful flush/close. Spooler
submission is not physical confirmation. Physical inspection records the
confirmed and rejected parts; uncertain submissions are not confirmed. The
ordinary count increments once per confirmed logical job/entry, not per sheet.
Archive recipes retain all fragment positions, with unobserved faces unknown.
Combined output updates both representations in the same delta. Reuse of a
revision is allowed only with the same recipe and matching physical IDs.

Observations are checkpointed after each submission or confirmation, while the
slot remains Reserved. The preceding unpinned Ready delta is retained inside
that bounded slot so a new interrupted job cannot discard prior results.
At completion the reservation becomes Ready. A worker attempts the KDBX commit;
reopening the source or clicking the footer retries a Ready slot without printing.
Unpinned Ready deltas can be compacted into the next reservation. A pinned or
Reserved/uncertain slot cannot safely be overwritten; it must be resolved first.
A crash before completing the output leaves a Reserved slot, which is deliberately
not replayed as physical evidence. Explicit recovery of uncertain reservations
is follow-up management work. No periodic polling or background service.

Legacy JSON is read-only in real sessions; existing history can still be viewed.
New status projections and session history are not written back to that JSON.
Migration, history management and clearing are subsequent work. No secret hash
is introduced: ordinary cross-job verification and archive reproducibility need
the verification-key audit described in the technical design. Verification is
unknown; ordinary parts are not combined across jobs without content proof.

The new regression cases exercise the ordinary collector, cancellation,
compaction, confirmation, partial and uncertain results, commit/retry and
protected reservation, and combined archive/ordinary results. The GUI, printer, hardware factors and archive physical
output require further integration/interactive testing; no claim of completed
Windows validation is made by the patch alone.
