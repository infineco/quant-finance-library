"""Independent reference; read FinancePy without writing bytecode/JIT cache there.
Usage: NUMBA_CACHE_DIR=/tmp/qfl44-numba PYTHONDONTWRITEBYTECODE=1 \
  PYTHONPATH=/path/to/FinancePy python financepy_reference.py
Requires Python 3.12 and requirements-reference.txt. FinancePy revision recorded in docs/hull-white-tree.md.
"""
import numpy as np
from financepy.models.hw_tree import HWTree
from financepy.utils.global_types import ExerciseTypes

print("steps/year,bermudan-payer,bermudan-receiver")
for steps in (10, 20, 40, 80, 160, 320):
    model = HWTree(sigma=0.01, a=0.1, num_time_steps=5 * steps)
    times = np.array([0., 1., 2., 3., 4., 5., 6.])
    model.build_tree(5., times, np.exp(-0.03 * times))
    # Zero coupon at first exercise; subsequent annual coupons are ex-coupon
    # at later exercise dates. Unit par floating leg, fixed rate 3%, maturity 5.
    payer, receiver = model.bermudan_swaption(
        1., 5., 1., 1., np.array([1., 2., 3., 4., 5.]),
        np.array([0., 0.03, 0.03, 0.03, 0.03]), ExerciseTypes.BERMUDAN)
    print(f"{steps},{payer:.10f},{receiver:.10f}")
