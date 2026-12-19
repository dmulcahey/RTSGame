"""Offline contracts for the staged source and per-user build lease."""
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

import workspace as ws
sys.path.insert(0, str(ws.ROOT/'benchmark'))
import isolation


class Fixture(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="owned fixture ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.dest = self.root/'isolated copy'
        self.original = self.root/'source'
        self.original.write_text('original')
        self.key = 'Crossing/Assets/X.cs'
        self.baseline = {self.key: ws.sha(self.original), self.key+'.meta': ws.sha(self.original)}
        self.h = ws.sha(self.original)
        self.rev = '1' * 40

    def export(self, dest, rev):
        for key in self.baseline:
            (dest/key).parent.mkdir(parents=True, exist_ok=True)
            (dest/key).write_text('original')
        return dict(self.baseline)

    def overlay(self, name, entries):
        path = self.root/name
        path.write_text(json.dumps({k: dict(before=a, after=ws.sha(b) if b else None,
                                            file=b.name if b else None) for k, a, b in entries}))
        return path

    def build(self, *layers):
        with mock.patch.object(ws, 'git', return_value=self.rev.encode()), mock.patch.object(ws, 'export', self.export):
            return ws.create(self.dest, self.rev, layers)

    def test_ordered_change_add_remove_and_reuse(self):
        new = self.root/'candidate'
        new.write_text('new')
        key = 'Crossing/Assets/Y.cs'
        a = self.overlay('a', [(self.key, self.h, new), (key, None, new),
                               (key+'.meta', None, self.original)])
        b = self.overlay('b', [(self.key, ws.sha(new), None), (self.key+'.meta', self.h, None)])
        result = self.build(a, b)
        self.assertEqual((result['inputs'], result['changes']), (2, 5))
        self.assertFalse((self.dest/self.key).exists())
        self.assertEqual(self.original.read_text(), 'original')
        inode = (self.dest/key).stat().st_ino
        for folder in ['Temp', 'Logs', 'Library', 'UserSettings']:
            (self.dest/'Crossing'/folder).mkdir()
        owner = ['--owner', result['owner']]
        with mock.patch.object(ws, 'ROOT', self.dest):
            self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])
            with self.assertRaisesRegex(ValueError, 'Unowned workspace'):
                ws.main(['remove', str(self.dest), *owner])
        for _ in range(2):
            self.assertTrue(ws.main(['reset', str(self.dest), *owner])['verified'])
            self.assertEqual((self.dest/key).stat().st_ino, inode)
        self.assertTrue((self.dest/'Crossing/Library').is_dir())
        self.assertFalse((self.dest/'Crossing/Temp').exists())
        with self.assertRaises(ValueError):
            ws.main(['remove', str(self.dest), '--owner', 'stale'])
        with ws.lease(self.dest, result['owner']):
            with self.assertRaises(BlockingIOError):
                ws.main(['remove', str(self.dest), *owner])
        (self.dest/key).write_text('invalid')
        with self.assertRaisesRegex(ValueError, 'Staged input changed'):
            ws.main(['verify', str(self.dest)])
        ws.main(['remove', str(self.dest), *owner])
        self.assertFalse(self.dest.exists())

    def test_invalid_sources(self):
        link = self.root/'link'
        link.symlink_to(self.original)
        for row in [[(self.key, 'wrong', self.original)], [('Crossing/Assets/Y.cs', None, self.original)],
                    [('Crossing/../z', None, self.original)], [('other/file', None, self.original)],
                    [(self.key, self.h, link)], [(self.key, self.h, None)]]:
            with self.subTest(row=row), self.assertRaises(ValueError):
                self.build(self.overlay('bad', row))
            self.assertFalse(self.dest.exists())
        self.assertFalse(list(self.root.glob('.sealing-*')))

    def test_capture_race_and_interrupted_copy(self):
        other = self.root/'other'
        other.write_text('new')
        layer = self.overlay('edit', [(self.key, self.h, other)])
        copy = ws.shutil.copyfile
        def race(a, b):
            copy(a, b)
            a.write_text('moved')
        with mock.patch.object(ws.shutil, 'copyfile', race), self.assertRaisesRegex(ValueError, 'during capture'):
            self.build(layer)
        other.write_text('new')
        with mock.patch.object(ws.shutil, 'copyfile', side_effect=KeyboardInterrupt), self.assertRaises(KeyboardInterrupt):
            self.build(layer)
        self.assertFalse(self.dest.exists())
        self.assertFalse(list(self.root.glob('.sealing-*')))
        self.build(layer)

    def test_real_stop_during_archive(self):
        # Stall both ends of the pipe. A stop to the parent alone must reap
        # both children, even when git cannot make progress writing to tar.
        binary = self.root/'bin'
        binary.mkdir()
        git = binary/'git'
        tar = binary/'tar'
        git.write_text("""#!/bin/sh
case "$3" in
    rev-parse) echo 1111111111111111111111111111111111111111 ;;
    ls-tree) exit 0 ;;
    archive) echo $$ > "$PROBE/archive"; exec /bin/sleep 12 ;;
    *) exit 2 ;;
esac
""")
        tar.write_text('#!/bin/sh\necho $$ > "$PROBE/consumer"\nexec /bin/sleep 12\n')
        for script in (git, tar):
            script.chmod(0o700)
        env = dict(os.environ, PATH=str(binary)+os.pathsep+os.environ['PATH'], PROBE=str(self.root))
        for sig, group in ((signal.SIGTERM, False), (signal.SIGHUP, True)):
            with self.subTest(sig=sig, group=group):
                files = [self.root/'archive', self.root/'consumer']
                with subprocess.Popen([sys.executable, '-B', ws.__file__, 'create', self.dest],
                                      env=env, start_new_session=True) as parent:
                    deadline = time.monotonic()+5
                    while not all(p.is_file() and p.stat().st_size for p in files) and time.monotonic()<deadline:
                        if parent.poll() is not None:
                            self.fail('Archive did not reach the stop fixture')
                        time.sleep(.03)
                    (os.killpg if group else os.kill)(parent.pid, sig)
                    self.assertEqual(parent.wait(timeout=6), 128+sig)
                for path in files:
                    with self.assertRaises(ProcessLookupError):
                        os.kill(int(path.read_text()), 0)
                    path.unlink()
                self.assertEqual(self.original.read_text(), 'original')
                self.assertFalse(self.dest.exists())
                self.assertFalse(list(self.root.glob('.sealing-*')))


class Isolation(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix='isolation-rehearsal-')
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.start = [sys.executable, '-B', '-c',
            'import sys; from pathlib import Path; sys.path.insert(0,sys.argv[1]); import isolation as m; '
            'm.LOCK=Path(sys.argv[2]); sys.exit(m.main(sys.argv[3:]))',
            str(Path(isolation.__file__).parent), str(self.root/'lock')]
        self.env = {k:v for k,v in os.environ.items() if k not in ('MERIDIAN_OWNER', 'MERIDIAN_TICKET')}

    def test_preview_waits_only_for_the_package_manager_to_exit(self):
        package='/engine/UnityPackageManager'
        with mock.patch.object(isolation,'owned'), mock.patch.object(isolation.time,'sleep') as wait, \
                mock.patch.object(isolation.subprocess,'check_output',side_effect=[package,'']):
            isolation.check('editor-preview')
            wait.assert_called_once_with(2)
        for processes, waits in [(package,10),(package+'\n/engine/Unity',0)]:
            with self.subTest(processes=processes), mock.patch.object(isolation,'owned'), \
                    mock.patch.object(isolation.time,'sleep') as wait, \
                    mock.patch.object(isolation.subprocess,'check_output',return_value=processes):
                with self.assertRaisesRegex(SystemExit,'blocked by .*UnityPackageManager'):
                    isolation.check('editor-preview')
                self.assertEqual(wait.call_count,waits)

    def test_inheritance(self):
        result = subprocess.run(self.start + ['--resource','editor'] + self.start + self.start + ['owned'],
                                env=self.env, capture_output=True, text=True, timeout=12)
        self.assertEqual(result.returncode, 0, result.stderr)
        invalid = subprocess.run(self.start + ['--resource','player','true'],
                                 env=dict(self.env, MERIDIAN_OWNER=str(os.getpid()), MERIDIAN_TICKET='a'*48),
                                 capture_output=True, text=True, timeout=12)
        self.assertIn('Invalid inherited', invalid.stderr)
        self.assertNotEqual(invalid.returncode, 0)
        managed = subprocess.run(self.start + ['--resource', 'managed', *self.start, 'owned'],
                                 env=self.env, capture_output=True, timeout=12)
        self.assertNotEqual(managed.returncode, 0)

    def test_stall_excludes_competitors_then_releases(self):
        marker = self.root/'ready'
        other = subprocess.Popen(['/bin/sleep', '30'])
        def finish():
            if other.poll() is None:
                other.terminate()
            other.wait()
        self.addCleanup(finish)
        task = self.start + ['--timeout','1.5',sys.executable,'-c',
            'import sys,time,pathlib; pathlib.Path(sys.argv[1]).touch(); time.sleep(40)', str(marker)]
        with subprocess.Popen(task, env=self.env, stderr=subprocess.PIPE) as current:
            end = time.monotonic()+4
            while not marker.exists() and time.monotonic()<end and current.poll() is None:
                time.sleep(.04)
            self.assertTrue(marker.exists())
            rival = subprocess.run(self.start+['--resource','measure','--wait','.1','true'],
                                   env=self.env, capture_output=True, timeout=4)
            self.assertIn(b'wait expired', rival.stderr)
            self.assertNotEqual(rival.returncode, 0)
            subprocess.run(self.start+['--wait','6','true'], env=self.env, check=True, timeout=9)
            self.assertEqual(current.wait(timeout=2), 124)
            self.assertIsNone(other.poll())

    def test_owner_interruption(self):
        marker = self.root/'child'
        with subprocess.Popen(self.start+[sys.executable,'-c',
                'import os,pathlib,sys,time;pathlib.Path(sys.argv[1]).write_text(str(os.getpid()));time.sleep(30)',
                str(marker)], env=self.env) as proc:
            end = time.monotonic()+4
            while not marker.exists() and time.monotonic()<end and proc.poll() is None:
                time.sleep(.04)
            proc.terminate()
            self.assertEqual(proc.wait(timeout=8), 128+signal.SIGTERM)
        with self.assertRaises(ProcessLookupError):
            os.kill(int(marker.read_text()), 0)
        subprocess.run(self.start+['true'], env=self.env, check=True, timeout=4)


if __name__ == '__main__':
    unittest.main()
