"""Row schema, status taxonomy and classification shared by every area.

A comparison is one row::

    area, item, case, infine, quantlib, abs_diff, rel_diff, raw_status, status, note, allowlist_id

``raw_status`` is what the numbers say; ``status`` is the final verdict after the allowlist (see ``gate.py``).

Raw statuses (assigned here, by tolerance):
  identical      rel diff <= 1e-9 or abs diff <= 1e-12 (non numeric values: equal)
  close          rel diff <= 1e-5 or abs diff <= 1e-8 (quadrature / solver tolerance, cause identified)
  mc-consistent  Monte Carlo value within 3 standard errors of the reference
  gap            anything else; an area may also force ``gap`` on aggregate rows (e.g. "N of M cases differ")
Final statuses add:
  convention     a ``gap`` that the allowlist explains (documented difference of convention or of QuantLib behaviour)
  skipped        not run on this host (Longstaff-Schwartz on arm64); never fails the gate
"""
IDENTICAL, CLOSE, MC_CONSISTENT, CONVENTION, GAP, SKIPPED = (
    "identical", "close", "mc-consistent", "convention", "gap", "skipped")
STATUS_ORDER = [GAP, CONVENTION, SKIPPED, MC_CONSISTENT, CLOSE, IDENTICAL]  # worst first
# Statuses an area may force on a row (everything else is derived from the numbers or from the allowlist).
FORCEABLE = (IDENTICAL, CLOSE, GAP)

REL_IDENTICAL, ABS_IDENTICAL = 1e-9, 1e-12
REL_CLOSE, ABS_CLOSE = 1e-5, 1e-8
MC_SIGMAS = 3.0


def classify(a, b, mc_stderr=None):
    """Return (raw_status, abs_diff, rel_diff) of InFine value ``a`` against the reference ``b``."""
    if isinstance(a, str) or isinstance(b, str) or a is None or b is None:
        return (IDENTICAL if a == b else GAP), None, None
    ad = abs(a - b)
    rd = ad / max(abs(b), 1e-300) if b != 0 else ad
    if mc_stderr is not None:
        return (MC_CONSISTENT if ad <= MC_SIGMAS * mc_stderr else GAP), ad, rd
    if rd <= REL_IDENTICAL or ad <= ABS_IDENTICAL:
        return IDENTICAL, ad, rd
    if rd <= REL_CLOSE or ad <= ABS_CLOSE:
        return CLOSE, ad, rd
    return GAP, ad, rd


class Recorder:
    """Collects the rows of one area."""

    def __init__(self, area):
        self.area, self.rows = area, []

    def add(self, item, case, infine, quantlib, note="", mc_stderr=None, status=None):
        """Record one comparison.

        ``item`` names the function or feature (rows with the same item are grouped in the summary), ``case`` the
        inputs. Numbers are classified by tolerance; pass ``mc_stderr`` for a Monte Carlo value. ``status`` forces
        identical / close / gap, for aggregate rows (counts, "N/M OK") or a documented custom tolerance. A difference of
        convention is never set here: it is declared in allowlist.json with its justification.
        """
        if status is not None and status not in FORCEABLE:
            raise ValueError(f"status {status!r} cannot be forced; allowed: {FORCEABLE}")
        st, ad, rd = classify(infine, quantlib, mc_stderr)
        if status:
            st = status
        self.rows.append(dict(area=self.area, item=item, case=case, infine=infine, quantlib=quantlib,
                              abs_diff=ad, rel_diff=rd, raw_status=st, status=st, note=note, allowlist_id=None))

    def skip(self, item, case, reason):
        """Record a case that cannot run on this host."""
        self.rows.append(dict(area=self.area, item=item, case=case, infine=None, quantlib=None, abs_diff=None,
                              rel_diff=None, raw_status=SKIPPED, status=SKIPPED, note=reason, allowlist_id=None))
