"""Exercise the actual Metal kernel without loading an editor or measuring FPS."""
import ctypes as c
from pathlib import Path
import sys
import time

bundle = Path(sys.argv[1] if len(sys.argv) > 1 else 'Assets/Plugins/TwoRoomsMetal.bundle')
lib = c.CDLL(str(bundle.resolve() / 'Contents/MacOS/TwoRoomsMetal'))
ptr = c.c_void_p
lib.TRCreate.restype = ptr
lib.TRSubmit.argtypes = [ptr, ptr, c.c_int, ptr, c.c_int]
lib.TRPoll.argtypes = [ptr, ptr, c.c_int]
lib.TRDestroy.argtypes = [ptr]
lib.TRDestroy.restype = None


class Hit(c.Structure):
    _fields_ = [('distance', c.c_float), ('face', c.c_int)]


context = lib.TRCreate()
if not context:
    sys.exit('Metal hardware RT unavailable or native shader failed')

try:
    for z, rebuild in ((2, True), (2, False), (4, True)):
        vertices = (c.c_float * 24)(-1,-1,z,0, 1,-1,z,0, 1,1,z,0,
                                     -1,-1,z,0, 1,1,z,0, -1,1,z,0)
        samples = (c.c_float * 24)(0,0,0,8, 0,0,1,0, 0,0,0,8, 1,0,0,0,
                                    0,0,0,1, 0,0,1,0)
        results = (Hit * 3)()
        if not lib.TRSubmit(context, vertices, int(rebuild), samples, 3):
            sys.exit('Could not enqueue test batch')
        deadline = time.monotonic() + 10
        while (count := lib.TRPoll(context, results, 3)) == 0:
            if time.monotonic() > deadline:
                sys.exit('GPU timeout')
            time.sleep(.001)
        if count != 3 or [r.face for r in results] != [0, -1, -1] or abs(results[0].distance - z) > .001:
            sys.exit(f'Incorrect intersections: {[(r.distance, r.face) for r in results]}')
    print('Metal RT PASS: hit, miss, range, geometry reuse and rebuild')
finally:
    lib.TRDestroy(context)
