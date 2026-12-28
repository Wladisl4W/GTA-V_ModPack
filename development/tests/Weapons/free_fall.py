"""Passive 2D joints, equal point masses, no collisions. Not a GTA emulator."""
from math import atan2, degrees, dist, hypot
from statistics import median
from random import Random

# Pelvis, chest, head, then pairs of hands/elbows and knees/feet.
POSE = [(0, 0), (0, .52), (0, .79),
        (-.22, .31), (-.28, .04), (.22, .31), (.28, .04),
        (-.09, -.43), (-.1, -.88), (.09, -.43), (.1, -.88)]
LINKS = [(i, j, dist(POSE[i], POSE[j])) for i, j in
         [(0, 1), (1, 2), (1, 3), (3, 4), (1, 5), (5, 6),
          (0, 7), (7, 8), (0, 9), (9, 10)]]


def drop(speed, steps=96, dt=1/120):
    p = [list(v) for v in POSE]
    prev = [v[:] for v in p]
    # Opposite horizontal velocities at chest and pelvis, zero net impulse.
    prev[1][0] -= speed * dt
    prev[0][0] += speed * dt
    for _ in range(steps):
        prev, p = p, [[2*x-u, 2*y-v-9.81*dt*dt]
                      for (x, y), (u, v) in zip(p, prev)]
        for _ in range(8):
            for i, j, length in LINKS:
                a, b = p[i], p[j]
                dx, dy = b[0]-a[0], b[1]-a[1]
                k = .5*(1-length/hypot(dx, dy))
                a[0] += k*dx
                a[1] += k*dy
                b[0] -= k*dx
                b[1] -= k*dy
    tilt = degrees(atan2(p[1][0]-p[0][0], p[1][1]-p[0][1]))
    center = tuple(sum(axis)/len(p) for axis in zip(*p))
    return tilt, center


if __name__ == '__main__':
    base, center = drop(0)
    assert abs(base) < 1e-6
    rng = Random(42)
    trials = [drop(rng.choice((-1, 1))*rng.uniform(.2, .6)) for _ in range(64)]
    assert all(dist(c, center) < 1e-6 for _, c in trials)
    assert min(a for a, _ in trials) < -10 and max(a for a, _ in trials) > 10
    print(f'At 0.8 s: passive tilt {base:.1f} deg, paired impulses median absolute tilt '
          f'{median(abs(a) for a, _ in trials):.1f} deg. Same center of mass in 64/64 trials.')
