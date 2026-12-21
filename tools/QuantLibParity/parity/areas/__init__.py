"""Comparison areas. Each module exposes ``run(harness, rec)``: run the InFine harness, compute the QuantLib side, ``rec.add`` rows.

To add an area, create the module, write its C# counterpart in harness/Areas, and register it here and in
harness/Program.cs (see README, "Adding a case").
"""
import collections

from . import sabr
from . import closedform, digitals, hwdual, localvol, market, mesher, misc, models, multicurve, ois, overnight, pde, ratesvol

AREAS = collections.OrderedDict((m.NAME, m) for m in (closedform, digitals, models, market, overnight, ois, multicurve, misc, mesher, localvol, ratesvol, pde, hwdual))
AREAS[sabr.NAME] = sabr
