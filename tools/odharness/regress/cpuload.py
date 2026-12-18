"""Busy loop for SECONDS: one core of load (a blast's server tick on the same machine). Usage: python -I cpuload.py SECONDS"""
import sys
import time

end = time.time() + float(sys.argv[1])
n = 0
while time.time() < end:
    n += 1
