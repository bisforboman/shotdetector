"""Prints the OpenCV that `import cv2` loads, with the FFmpeg inside it, and fails unless it is the pinned one:

  python tools/check-opencv.py 5.1.0.95

CI runs it after installing scenedetect, whose frames come from that FFmpeg. scenedetect requires opencv-python, and the
other OpenCV packages (opencv-python-headless, the contrib ones) install the same cv2 folder: with two of them, the last
one installed is what cv2 is, whatever the other's pin says. So there must be one, opencv-python, at that version.
"""
import re
import sys
from importlib.metadata import distributions

import cv2

pin = sys.argv[1]
installed = sorted({(d.metadata["Name"].lower().replace("_", "-"), d.version) for d in distributions()
                    if (d.metadata["Name"] or "").lower().startswith("opencv")})
avcodec = re.search(r"avcodec:\s+YES \(([\d.]+)\)", cv2.getBuildInformation())
print(f"cv2 {cv2.__version__}, libavcodec {avcodec.group(1) if avcodec else 'none'}; installed: "
      + ", ".join(f"{name} {version}" for name, version in installed))

if installed != [("opencv-python", pin)]:
    sys.exit(f"::error::check-opencv.py: expected opencv-python {pin} and no other OpenCV package")
# cv2's own version has no build number: 5.1.0 for 5.1.0.95.
if cv2.__version__ != pin.rpartition(".")[0]:
    sys.exit(f"::error::check-opencv.py: cv2 is {cv2.__version__}, not opencv-python {pin}'s")
