# The same program as speed.kn, for comparison:  python speed.py
import time


def fib(n):
    return n if n < 2 else fib(n - 1) + fib(n - 2)


def is_prime(n):
    if n < 2:
        return False
    if n % 2 == 0:
        return n == 2
    i = 3
    while i * i <= n:
        if n % i == 0:
            return False
        i += 2
    return True


def collatz_len(start):
    x, steps = start, 1
    while x != 1:
        x = x // 2 if x % 2 == 0 else 3 * x + 1
        steps += 1
    return steps


def timed(label, fn):
    t = time.perf_counter()
    fn()
    print(f"{label}: {(time.perf_counter() - t) * 1000:.3f} ms")


def b1():
    print("   fib(35) =", fib(35))


def b2():
    print("   primes =", sum(1 for i in range(2_000_000) if is_prime(i)))


def b3():
    best = best_at = 0
    for i in range(1, 1_000_000):
        n = collatz_len(i)
        if n > best:
            best, best_at = n, i
    print("   longest chain:", best_at, "->", best, "steps")


def b4():
    s = 0
    for i in range(1_000_000_000):
        s += i
    print("   sum =", s)


def b5():
    print("   fib(27) =", fib(27))


print("=== Python speed demo ===")
timed("1) fib(35), 30M calls", b1)
timed("2) primes below 2M", b2)
timed("3) collatz below 1M", b3)
timed("4) 1 billion loop", b4)
timed("5) fib(27)", b5)
