import math


FINGER_JOINTS = (
    (5, 6, 7, 8),
    (9, 10, 11, 12),
    (13, 14, 15, 16),
    (17, 18, 19, 20),
)
THUMB_JOINTS = (1, 2, 3, 4)


def _xyz(point):
    if hasattr(point, "x"):
        return float(point.x), float(point.y), float(point.z)
    return float(point[0]), float(point[1]), float(point[2])


def _distance(a, b):
    pa = _xyz(a)
    pb = _xyz(b)
    return math.sqrt(sum((pa[i] - pb[i]) ** 2 for i in range(3)))


def _joint_angle(a, b, c):
    pa = _xyz(a)
    pb = _xyz(b)
    pc = _xyz(c)
    ba = tuple(pa[i] - pb[i] for i in range(3))
    bc = tuple(pc[i] - pb[i] for i in range(3))
    lengths = math.sqrt(sum(v * v for v in ba)) * math.sqrt(sum(v * v for v in bc))
    if lengths < 1e-8:
        return 0.0
    cosine = sum(ba[i] * bc[i] for i in range(3)) / lengths
    return math.degrees(math.acos(max(-1.0, min(1.0, cosine))))


def _finger_extended(landmarks, chain):
    mcp, pip, dip, tip = chain
    pip_angle = _joint_angle(landmarks[mcp], landmarks[pip], landmarks[dip])
    dip_angle = _joint_angle(landmarks[pip], landmarks[dip], landmarks[tip])
    reach = _distance(landmarks[mcp], landmarks[tip])
    proximal = _distance(landmarks[mcp], landmarks[pip])
    return pip_angle >= 150.0 and dip_angle >= 135.0 and reach >= proximal * 1.6


def _finger_curled(landmarks, chain):
    mcp, pip, dip, tip = chain
    proximal = _distance(landmarks[mcp], landmarks[pip])
    return (proximal > 1e-6
            and _joint_angle(landmarks[mcp], landmarks[pip], landmarks[dip]) < 125.0
            and _distance(landmarks[mcp], landmarks[tip]) < proximal * 1.9)


def classify_hand(landmarks):
    """Return one/two/three/open_palm/fist or None for an unsupported pose."""
    if landmarks is None or len(landmarks) < 21:
        return None
    if any(not math.isfinite(v) for point in landmarks for v in _xyz(point)):
        return None
    if _distance(landmarks[0], landmarks[9]) < 1e-5:
        return None

    fingers = tuple(_finger_extended(landmarks, joints) for joints in FINGER_JOINTS)
    curled = tuple(_finger_curled(landmarks, joints) for joints in FINGER_JOINTS)
    # A partly flexed finger is unknown, not automatically curled.
    if any(not extended and not folded for extended, folded in zip(fingers, curled)):
        return None
    thumb_extended = (
        _joint_angle(landmarks[THUMB_JOINTS[0]], landmarks[THUMB_JOINTS[1]], landmarks[THUMB_JOINTS[2]]) >= 145.0
        and _joint_angle(landmarks[THUMB_JOINTS[1]], landmarks[THUMB_JOINTS[2]], landmarks[THUMB_JOINTS[3]]) >= 140.0
        and _distance(landmarks[THUMB_JOINTS[1]], landmarks[THUMB_JOINTS[3]])
        >= _distance(landmarks[THUMB_JOINTS[1]], landmarks[THUMB_JOINTS[2]]) * 1.25
    )

    if thumb_extended and all(fingers):
        return "open_palm"
    if thumb_extended:
        return None
    if fingers == (True, False, False, False):
        return "one"
    if fingers == (True, True, False, False):
        return "two"
    if fingers == (True, True, True, False):
        return "three"
    if not any(fingers):
        return "fist"
    return None
