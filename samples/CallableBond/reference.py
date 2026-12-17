"""Independent continuous-time Hull--White zero-coupon bond option reference.
Run: python3 samples/CallableBond/reference.py (standard library only).
Prices per 100; exercise after any same-day coupon; zero coupon here.
"""
from datetime import date
from math import erf, exp, log, sqrt

start, exercise, maturity = date(2025, 1, 15), date(2027, 1, 15), date(2030, 1, 15)
t, T = (exercise-start).days/365, (maturity-start).days/365
r, a, sigma, strike = 0.04, 0.03, 0.01, 90.0
p, q = exp(-r*t), exp(-r*T)
std = sigma * (1-exp(-a*(T-t)))/a * sqrt((1-exp(-2*a*t))/(2*a))
n = lambda x: (1+erf(x/sqrt(2)))/2
d1 = log(100*q/(strike*p))/std + std/2
d2 = d1-std
call = 100*q*n(d1)-strike*p*n(d2)
put = call - 100*q + strike*p
print(f"straight={100*q:.12f} callable={100*q-call:.12f} puttable={100*q+put:.12f}")

# A genuine coupon-bearing bond: exercise immediately AFTER year-4 coupon,
# hence the remaining asset is 105 units of the year-5 zero coupon.
t = (date(2029, 1, 15)-start).days/365
p, q, strike = exp(-r*t), exp(-r*T), 100.0
std = sigma * (1-exp(-a*(T-t)))/a * sqrt((1-exp(-2*a*t))/(2*a))
d1 = log(105*q/(strike*p))/std + std/2
d2 = d1-std
call = 105*q*n(d1)-strike*p*n(d2)
put = call - 105*q + strike*p
straight = sum(5*exp(-r*((date(2025+y, 1, 15)-start).days/365)) for y in range(1, 6)) + 100*q
print(f"coupon straight={straight:.12f} callable={straight-call:.12f} puttable={straight+put:.12f}")
