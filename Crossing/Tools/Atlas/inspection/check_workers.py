"""Fixed torso patches in the two 1440 × 900 registered market views only."""
from pathlib import Path
import sys
from PIL import Image
import numpy as np

# Inside the foreground coat, the recipient's shirt and the far display attendant.
# The seller is mostly occluded by the tray. Confirm that actor and hands visually.
PATCHES = {"pier": (567,698), "customer": (821,628), "display": (1141,614)}


def check(folder):
    errors=[]
    log=(folder/'metal.log').read_text()
    for view in ('ward0_0-plate','ward1_1-plate'):
        logs=[s for s in log.splitlines() if s.startswith(f'ATLASWORKERS {view} neutral ')]
        if len(logs)!=1 or any(name not in logs[0] for name in ('HarborEast','FreightEast')):
            errors.append(f'{view} worker set incomplete')
        rgb=[]
        for name in ('baseline','neutral','final'):
            image=Image.open(folder/f'{view}-inspect-{name}.jpg').convert('RGB')
            if image.size!=(1440,900):raise ValueError("Re-register patches for changed framing")
            rgb.append(np.asarray(image,float))
        for key,(x,y) in PATCHES.items():
            samples=[a[y-5:y+5,x-5:x+5] for a in rgb]
            chroma=[float(np.mean(np.ptp(a,axis=2))) for a in samples]
            neutral,restore=[float(np.abs(a-samples[0]).mean()) for a in samples[1:]]
            print(view,key,'chroma',chroma,'mean changes',neutral,restore)
            # JPEG contamination around boundaries is visible in the local controls.
            if not (chroma[1] < min(chroma[0],chroma[2])*.5 and neutral>restore):
                errors.append(f'{view} {key} missing neutral separation or restoration')
    if errors:raise ValueError(errors)


if __name__=='__main__':
    check(Path(sys.argv[1]))
