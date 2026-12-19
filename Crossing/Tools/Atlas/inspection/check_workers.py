"""Reject retired market figures. The old clothing patches are no longer targets."""
from pathlib import Path
import re
import sys


def check_view(log, view):
    matches = re.findall(r'^ATLASFIGURES ' + re.escape(view) + r' renderers=(\d+) retired=(\d+)$', log, re.M)
    if len(matches) != 1 or int(matches[0][0]) < 1 or int(matches[0][1]) != 0:
        raise ValueError(f'{view}: missing, empty, duplicate or contaminated renderer inventory {matches}')


def check(folder):
    log = (folder/'metal.log').read_text()
    for view in ('ward0_0-plate', 'ward1_1-plate'):
        check_view(log, view)


if __name__ == '__main__':
    check(Path(sys.argv[1]))
