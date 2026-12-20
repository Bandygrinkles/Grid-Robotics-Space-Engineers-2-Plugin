"""The rig editor's backdrop's shell (read by forge_rig_stage.py): a cube's six faces blown out onto a sphere, each one's
middle and the way up as it is seen from inside, in the editor's stage's own space (Y up, -Z ahead). Its right is
middle x up, its down is -up."""
RADIUS = 2500.0  # the shell's (metres): far more than the view's distance, a ship's too (200 m)
SEGMENTS = 32      # quads along a face's edge
FACES = {
    "front": ((0, 0, -1), (0, 1, 0)), "back": ((0, 0, 1), (0, 1, 0)),
    "right": ((1, 0, 0), (0, 1, 0)), "left": ((-1, 0, 0), (0, 1, 0)),
    "top": ((0, 1, 0), (0, 0, 1)), "bottom": ((0, -1, 0), (0, 0, -1)),
}


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def frame(name):
    """A face's middle, right and down."""
    n, up = FACES[name]
    return n, cross(n, up), tuple(-c for c in up)
