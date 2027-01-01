"""Early retirement controls for missing historical source hashes and interrupted writes.

The source owner must prove a fresh reconstruction before releasing its lease.
These offline fixtures depend on Darwin, local Git, pinned Python Zstandard
and an independent Zstandard command-line reader for the stored objects.
Only synthetic data is read. Cost scales with this small corpus, not project
history. Revisit the controls when source metadata, storage or Git policy changes.
"""
from concurrent.futures import ThreadPoolExecutor
import ctypes
import errno
import hashlib
import json
import os
from pathlib import Path
import pwd
import stat
import subprocess
import tempfile
import unittest
from unittest import mock

import toolchain
import workspace_archive as archive


class Archive(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix='crossing-archive-test-')
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.source = self.root/'input'
        self.source.mkdir(mode=0o700)
        self.a = self.source/'run.sh'
        self.a.write_bytes(b'#!/bin/sh\nexit 0\n')
        self.a.chmod(0o751)
        self.digest = hashlib.sha256(self.a.read_bytes()).hexdigest()
        self.store = self.root/'store'
        self.dest = self.root/'restored'
        self.manifest = self.store/'manifests'/'first.json'
        self.obj = self.store/'objects'/(self.digest+'.zst')

    def test_archive_cli_needs_separate_maintenance_exclusion(self):
        scheduler = mock.MagicMock()
        scheduler.owned.return_value = 'light'
        args = ['pack', str(self.store), 'trial', str(self.source)]
        scheduler.maintenance.side_effect = BlockingIOError('calibration reserved')
        with self.assertRaises(BlockingIOError):
            archive.scheduled(args, scheduler)
        self.assertFalse(self.store.exists())
        scheduler.maintenance.side_effect = None
        self.assertTrue(archive.scheduled(args, scheduler)['verified'])

    def pack(self, name='first', **kwargs):
        return archive.pack(self.store, name, self.source, **kwargs)

    def check(self):
        return archive.verify(self.store, 'first', source=self.source)

    def restore(self):
        return archive.restore(self.store, 'first', self.dest)

    def mutate(self, path, payload):
        path.chmod(0o600)
        path.write_bytes(payload)
        path.chmod(0o400)

    def test_complete_tree_metadata_deduplication_and_discovery(self):
        nested = self.source/'! nested'
        nested.mkdir(mode=0o700)
        (nested/'empty').mkdir(mode=0o750)
        (nested/'copy').write_bytes(self.a.read_bytes())
        (nested/'zero').touch()
        (nested/'report.bin').write_bytes(bytes(range(256)) * 5000)
        os.utime(self.a, ns=(1234567800000000000, 1234567800000000000))
        subprocess.run(['xattr', '-wx', 'crossing.synthetic', '007FFF', self.a], check=True)
        result = self.pack()
        self.assertEqual(result, self.check())
        self.assertEqual((result['files'], result['objects'], result['git']), (4, 3, 0))
        self.assertEqual(result['manifest'], str(self.manifest))
        self.assertTrue(result['verified'])
        data = json.loads(self.manifest.read_bytes())['archive']
        self.assertTrue(all('flags' not in row for row in (data['files'] | data['dirs']).values()))
        self.assertEqual(self.store.stat().st_mode & 0o077, 0)
        self.assertEqual(self.manifest.stat().st_mode & 0o777, 0o400)
        self.assertEqual(self.obj.stat().st_mode & 0o777, 0o400)
        reader = toolchain.executable('zstd', 'ZSTD_BIN')
        with mock.patch.dict(os.environ, ZSTD_BIN=str(self.root / 'missing-zstd'),
                             PATH=os.pathsep.join((str(reader.parent), os.defpath))):
            with self.assertRaisesRegex(ValueError, 'Missing zstd'):
                toolchain.executable('zstd', 'ZSTD_BIN')
        decoded = subprocess.check_output([reader, '-dq', '-c', self.obj], timeout=15)
        self.assertEqual(decoded, self.a.read_bytes())
        second = self.pack('second')
        self.assertNotEqual(result['sha256'], second['sha256'])
        self.assertEqual(len(list((self.store/'objects').iterdir())), 3)
        hits = archive.index(self.store, digest=self.digest)
        self.assertEqual([r['name'] for r in hits], ['first', 'second'])
        self.assertNotIn('verified', hits[0])
        self.assertEqual(set(hits[0]['matches']), {'! nested/copy', 'run.sh'})
        self.assertEqual(archive.index(self.store, path='no such file'), [])
        self.assertEqual(self.restore(), result)
        for path in self.source.rglob('*'):
            out = self.dest/path.relative_to(self.source)
            self.assertNotEqual(path.stat().st_ino, out.stat().st_ino)
            self.assertEqual(path.stat().st_mode, out.stat().st_mode)
            self.assertEqual(path.stat().st_mtime_ns, out.stat().st_mtime_ns)
            if path.is_file():
                self.assertEqual(out.read_bytes(), path.read_bytes())
        self.assertEqual(subprocess.check_output(['xattr', '-p', 'crossing.synthetic', self.dest/'run.sh']),
                         subprocess.check_output(['xattr', '-p', 'crossing.synthetic', self.a]))
        (self.dest/'run.sh').write_bytes(b'modified')
        self.assertEqual(self.check(), result)
        with self.assertRaises(ValueError):
            self.restore()
        self.assertEqual((self.dest/'run.sh').read_bytes(), b'modified')

    def test_hidden_finder_metadata_and_a_flag_only_file_round_trip_exactly(self):
        finder = self.source/'.DS_Store'
        finder.write_bytes(b'\x00\x00\x00\x01Bud1\xff\x00synthetic Finder bytes')
        finder_info = bytes.fromhex('5445585474747874400000000000000000000000000000000000000000000000')
        subprocess.run(['xattr', '-wx', 'com.apple.FinderInfo', finder_info.hex(), finder], check=True)
        os.chflags(self.a, stat.UF_HIDDEN)
        files = (finder, self.a)
        paths = {file.name: hashlib.sha256(file.read_bytes()).hexdigest() for file in files}
        result = self.pack(paths=paths)
        self.assertEqual(self.check(), result)
        data = json.loads(self.manifest.read_bytes())['archive']
        self.assertEqual({key: row['flags'] for key, row in data['files'].items()},
                         {file.name: stat.UF_HIDDEN for file in files})
        self.assertEqual(self.restore(), result)
        for source in files:
            recovered = self.dest/source.name
            original_stat, recovered_stat = source.stat(), recovered.stat()
            self.assertEqual(recovered.read_bytes(), source.read_bytes())
            self.assertEqual((recovered_stat.st_flags, recovered_stat.st_mode, recovered_stat.st_mtime_ns),
                             (stat.UF_HIDDEN, original_stat.st_mode, original_stat.st_mtime_ns))
        recovered_info = subprocess.check_output(['xattr', '-px', 'com.apple.FinderInfo', self.dest/finder.name])
        self.assertEqual(bytes.fromhex(recovered_info.decode()), finder_info)
        self.assertEqual(subprocess.check_output(['xattr', self.dest/self.a.name]), b'')

        # Finder metadata can drift while the approved selected byte hash holds.
        os.chflags(finder, 0)
        self.assertEqual(hashlib.sha256(finder.read_bytes()).hexdigest(), paths[finder.name])
        with self.assertRaisesRegex(ValueError, 'Source contents or metadata changed'):
            self.check()
        self.assertEqual(archive.verify(self.store, 'first'), result)

    def test_only_hidden_regular_file_flags_are_allowed_and_acl_refusals_remain(self):
        for path, flags in ((self.a, stat.UF_HIDDEN | stat.UF_NODUMP), (self.source, stat.UF_HIDDEN)):
            os.chflags(path, flags)
            try:
                with self.assertRaisesRegex(ValueError, 'Protect foreign, flagged or special-mode inputs'):
                    self.pack()
            finally:
                os.chflags(path, 0)
        self.assertFalse(self.manifest.exists())

        os.chflags(self.a, stat.UF_HIDDEN)
        user = pwd.getpwuid(os.getuid()).pw_name
        subprocess.run(['/bin/chmod', '+a', f'user:{user} allow read', self.a], check=True)
        with self.assertRaisesRegex(ValueError, 'custom access control lists'):
            self.pack()
        subprocess.run(['/bin/chmod', '-N', self.a], check=True)
        with mock.patch.object(archive.libc, 'acl_get_fd', return_value=None), \
                self.assertRaisesRegex(ValueError, 'Could not inspect access control list'):
            ctypes.set_errno(errno.ENOENT)  # Unrelated prior errno is no proof.
            self.pack()
        self.assertFalse(self.manifest.exists())
        self.assertTrue(self.pack()['verified'])

    def test_manifest_flags_are_typed_and_only_encoded_on_regular_files(self):
        self.pack()
        raw = self.manifest.read_bytes()
        for role, key, flags in (('dirs', '.', stat.UF_HIDDEN), ('files', 'run.sh', 0),
                                 ('files', 'run.sh', True), ('files', 'run.sh', '32768'),
                                 ('files', 'run.sh', stat.UF_HIDDEN | stat.UF_NODUMP)):
            with self.subTest(role=role, flags=flags):
                data = json.loads(raw)['archive']
                data[role][key]['flags'] = flags
                digest = hashlib.sha256(archive._encode(data)).hexdigest()
                self.mutate(self.manifest, archive._encode(dict(archive=data, sha256=digest)))
                with self.assertRaisesRegex(ValueError, 'Invalid (flags|metadata)'):
                    self.restore()
                self.assertFalse(self.dest.exists())
        self.mutate(self.manifest, raw)
        self.assertTrue(self.restore()['verified'])

    def test_cli_explicit_selection_and_same_name_retry(self):
        other = self.source/'irrelevant'
        other.write_bytes(b'outside the selection')
        paths = self.root/'paths.json'
        paths.write_text(json.dumps({'run.sh': self.digest}))
        args = ['pack', str(self.store), 'first', str(self.source), '--paths', str(paths)]
        result = archive.main(args)
        self.assertEqual(result['scope'], 'selection')
        stamp = self.manifest.stat()
        other.write_bytes(b'changed unrelated file')
        self.assertEqual(archive.main(args), result)
        self.assertEqual(self.manifest.stat().st_ino, stamp.st_ino)
        self.assertEqual(archive.main(['verify', str(self.store), 'first', '--source', str(self.source)]), result)
        self.assertEqual(archive.main(['restore', str(self.store), 'first', str(self.dest)]), result)
        self.assertEqual(archive.main(['index', str(self.store), '--path', 'run.sh'])[0]['name'], 'first')
        self.assertEqual([p.name for p in self.dest.iterdir()], ['run.sh'])
        with self.assertRaises(ValueError):
            self.pack()  # A selection cannot be reused as a whole-tree receipt.
        for value in ('null', '{}', '{"run.sh":"bad","run.sh":"bad"}'):
            paths.write_text(value)
            with self.assertRaises(ValueError):
                archive.main(args)

    def test_private_tmp_source_group_survives_user_temp_recovery(self):
        # Workspaces inherit wheel on the shared scratch volume. The normal
        # user temp can have a different group, even on the same volume.
        shared = Path('/private/tmp')
        source_group = shared.stat().st_gid
        parent = self.root if self.root.stat().st_gid == source_group else shared
        try:
            scratch = self.enterContext(tempfile.TemporaryDirectory(dir=parent))
        except PermissionError:
            self.fail(f'This test needs assigned private scratch inheriting group {source_group}')
        scratch = Path(scratch).resolve()
        src = scratch/'source'
        src.mkdir(mode=0o700)
        file = src/'receipt'
        file.write_text('immutable')
        self.assertEqual(src.stat().st_gid, source_group)
        self.assertEqual(file.stat().st_gid, source_group)

        target = self.root/'destination'
        target.mkdir(mode=0o700)
        if target.stat().st_gid == source_group:
            groups = (set(os.getgroups()) | {os.getegid()}) - {source_group}
            self.assertTrue(groups, 'This test needs an available destination group distinct from the source')
            os.chown(target, -1, min(groups, key=lambda gid: (gid != os.getegid(), gid)))
        self.assertNotEqual(target.stat().st_gid, source_group)
        self.assertEqual(target.stat().st_dev, scratch.stat().st_dev)
        self.dest = target/'restored'

        temporary = tempfile.TemporaryDirectory
        with mock.patch.object(tempfile, 'gettempdir', return_value=str(scratch)), \
                mock.patch.object(tempfile, 'TemporaryDirectory', wraps=temporary) as create:
            result = archive.pack(self.store, 'first', src)
            self.assertEqual(archive.verify(self.store, 'first', source=src), result)
            self.assertEqual(self.restore(), result)
            self.assertEqual(create.call_args_list, [mock.call(dir=scratch, prefix='crossing-recover-')]*3)
        self.assertEqual(self.dest.stat().st_gid, source_group)
        self.assertEqual((self.dest/'receipt').stat().st_gid, source_group)
        self.assertEqual((self.dest/'receipt').read_bytes(), file.read_bytes())

        path_stat = Path.stat

        def other_volume(path, *args, **kwargs):
            info = path_stat(path, *args, **kwargs)
            return mock.Mock(st_gid=info.st_gid, st_dev=info.st_dev+1) if path == shared else info

        self.dest = target/'unavailable'
        with mock.patch.object(tempfile, 'gettempdir', return_value=str(target)), \
                mock.patch.object(Path, 'stat', other_volume), \
                mock.patch.object(tempfile, 'TemporaryDirectory', wraps=temporary) as create:
            with self.assertRaisesRegex(ValueError, 'No same-volume recovery directory'):
                self.restore()
            create.assert_not_called()
        self.assertFalse(self.dest.exists())

    def test_changed_source_mode_and_membership_checked_on_resume(self):
        result = self.pack()
        (self.source/'new').write_text('new')
        with self.assertRaises(ValueError):
            self.check()
        self.a.chmod(0o600)
        with self.assertRaises(ValueError):
            self.pack()
        self.assertEqual(archive.verify(self.store, 'first'), result)
        self.assertEqual(self.restore(), result)
        self.assertEqual((self.dest/'run.sh').stat().st_mode & 0o777, 0o751)

    def test_changed_during_capture_never_publishes(self):
        original = archive._extract
        def changed(*args):
            original(*args)
            self.a.write_bytes(b'new')
        with mock.patch.object(archive, '_extract', side_effect=changed), self.assertRaises(ValueError):
            self.pack()
        self.assertFalse(self.manifest.exists())
        with self.assertRaises(ValueError):
            self.pack(paths={'run.sh': self.digest})
        self.assertEqual(self.a.read_bytes(), b'new')
        self.assertTrue(self.pack()['verified'])

    def test_changed_before_compression_does_not_poison_shared_object(self):
        original = archive._objects
        def changed(*args):
            self.a.write_bytes(b'new')
            return original(*args)
        with mock.patch.object(archive, '_objects', side_effect=changed), self.assertRaises(ValueError):
            self.pack()
        self.assertFalse(self.obj.exists())
        self.assertFalse(self.manifest.exists())

    def test_no_manifest_after_interruption_or_storage_errors(self):
        original = archive._publish
        for code in (errno.ENOSPC, errno.EROFS):
            with mock.patch.object(archive, '_publish', side_effect=OSError(code, os.strerror(code))):
                with self.assertRaises(OSError):
                    self.pack()
            self.assertFalse(self.obj.exists())
            self.assertFalse(self.manifest.exists())
        def stop(stage, dest):
            if dest == self.manifest:
                raise KeyboardInterrupt
            original(stage, dest)
        with mock.patch.object(archive, '_publish', side_effect=stop), self.assertRaises(KeyboardInterrupt):
            self.pack()
        inode = self.obj.stat().st_ino
        self.assertFalse(self.manifest.exists())
        self.assertEqual(archive.index(self.store), [])
        self.assertTrue(self.pack()['verified'])
        self.assertEqual(inode, self.obj.stat().st_ino)

    def test_concurrent_writers_share_one_canonical_object(self):
        with ThreadPoolExecutor(max_workers=3) as pool:
            results = list(pool.map(self.pack, ['first', 'second', 'first']))
        self.assertEqual(results[0], results[2])
        self.assertEqual(len(archive.index(self.store)), 2)
        self.assertEqual(list((self.store/'objects').iterdir()), [self.obj])

    def test_no_clobber_at_commit_boundary(self):
        original = archive._publish
        def intervene(stage, dest):
            if dest == self.manifest:
                dest.write_bytes(b'prior')
            original(stage, dest)
        with mock.patch.object(archive, '_publish', side_effect=intervene), self.assertRaises(FileExistsError):
            self.pack()
        self.assertEqual(self.manifest.read_bytes(), b'prior')

    def test_corrupt_or_missing_objects_never_publish_a_restore(self):
        self.pack()
        raw = self.obj.read_bytes()
        for altered in (b'', raw[:-2], raw+b'garbage'):
            self.mutate(self.obj, altered)
            with self.assertRaises(ValueError):
                self.restore()
            self.assertFalse(self.dest.exists())
        self.obj.rename(self.root/'missing')
        with self.assertRaises(FileNotFoundError):
            self.check()
        self.assertTrue(self.a.is_file())

    def test_strict_manifest_schema_and_traversal_even_with_recomputed_digest(self):
        self.pack()
        raw = self.manifest.read_bytes()
        for invalid in (raw[:-2], raw + b' ', raw.replace(b'run.sh', b'bad.sh'),
                        raw.replace(b'"version":1', b'"version":1,"version":1')):
            self.mutate(self.manifest, invalid)
            with self.assertRaises(ValueError):
                self.restore()
        for attack in ('missing', 'escape', 'alias', 'metadata', 'git'):
            data = json.loads(raw)['archive']
            if attack == 'missing':
                data['objects'].clear()
            elif attack == 'escape':
                data['files']['../escaped'] = data['files'].pop('run.sh')
            elif attack == 'alias':
                data['files']['RUN.sh'] = data['files']['run.sh']
            elif attack == 'metadata':
                data['files']['run.sh']['mode'] = 0o4755
            else:
                data['objects'][self.digest] = dict(git='HEAD', path='missing')
            digest = hashlib.sha256(archive._encode(data)).hexdigest()
            self.mutate(self.manifest, archive._encode(dict(archive=data, sha256=digest)))
            with self.assertRaises(ValueError):
                self.restore()
            self.assertFalse(self.dest.exists())
        self.assertFalse((self.root/'escaped').exists())

    def test_reject_links_special_files_and_unsafe_paths(self):
        outside = self.root/'external'
        outside.write_text('external')
        link = self.source/'link'
        for filename in ('/outside', '../escape', 'x/../y', './run.sh', 'a//b', 'C:/drive', '.git/index'):
            with self.subTest(filename=filename), self.assertRaises(ValueError):
                self.pack(paths={filename:self.digest})
        for name in ('../other', '', '..', 'a/b'):
            with self.assertRaises(ValueError):
                self.pack(name)
        for create in (lambda: link.symlink_to(outside), lambda: link.hardlink_to(outside),
                       lambda: os.mkfifo(link), lambda: link.symlink_to(self.root)):
            create()
            with self.assertRaises(ValueError):
                self.pack()
            link.unlink()
        self.assertEqual(outside.read_text(), 'external')
        self.assertFalse(self.manifest.exists())
        with self.assertRaises(ValueError):
            archive.pack(self.source/'nested', 'first', self.source)
        self.assertFalse((self.source/'nested').exists())

    def test_store_and_destination_are_private_without_link_aliases(self):
        self.pack()
        self.store.chmod(0o755)
        with self.assertRaises(ValueError):
            self.check()
        self.store.chmod(0o700)
        alias = self.root/'alias'
        alias.symlink_to(self.store)
        with self.assertRaises(ValueError):
            archive.verify(alias, 'first')
        with self.assertRaises(ValueError):
            archive.restore(self.store, 'first', self.source/'unsafe')
        self.obj.rename(self.root/'other')
        self.obj.symlink_to(self.root/'other')
        with self.assertRaises((OSError, ValueError)):
            self.restore()
        self.assertFalse(self.dest.exists())

    def test_reachable_git_exact_blob_changed_overlay_and_missing_dependency(self):
        # A synthetic object database exercises real Git cat-file batching.
        # Simulate only the retained tree and its reachability, without commits.
        repo = self.root/'repo'
        subprocess.run(['git', 'init', '--bare', '-q', repo], check=True)
        def blob(data):
            return subprocess.check_output(['git','-C',repo,'hash-object','-w','--stdin'], input=data).decode().strip()
        oid, changed = blob(self.a.read_bytes()), blob(b'old')
        (self.source/'changed').write_bytes(b'new')
        commit = '1' * 40
        tree = f'100755 blob {oid}\trun.sh\0' f'100644 blob {changed}\tchanged\0'
        def command(*args):
            return {'rev-parse':commit.encode(), 'for-each-ref':b'refs/heads/main',
                    'ls-tree':tree.encode()}[args[2]]
        with mock.patch.object(archive.ws, 'ROOT', repo), mock.patch.object(archive.ws, 'git', side_effect=command):
            try_clone = archive._clone_git_source
            cloned = []

            def note_clone(*args):
                cloned.append(try_clone(*args))
                return cloned[-1]

            with mock.patch.object(archive, '_blob', wraps=archive._blob) as read_blob, \
                 mock.patch.object(archive, '_clone_git_source', side_effect=note_clone) as clone_call:
                result = self.pack(revision=commit)
            self.assertEqual(clone_call.call_count, 1)
            self.assertEqual(clone_call.call_args.args[0], self.a)
            # Both object selection and independent recovery must read Git.
            exact = [call.args for call in read_blob.call_args_list if call.args[1] == oid]
            self.assertEqual(len(exact), 2)
            self.assertEqual(len(exact[1]), 2 if cloned[0] else 3)
            self.assertEqual((result['git'], result['objects']), (1, 1))
            self.assertFalse(self.obj.exists())

            def clone_error(code):
                def refused(*args):
                    ctypes.set_errno(code)
                    return -1
                return refused

            for code in (errno.EXDEV, errno.ENOTSUP, errno.ENOSYS):
                with self.subTest(code=code), \
                     mock.patch.object(archive.libc, 'fclonefileat', side_effect=clone_error(code)), \
                     mock.patch.object(archive, '_blob', wraps=archive._blob) as read_blob:
                    self.assertEqual(self.check(), result)
                    self.assertEqual(len(read_blob.call_args.args), 3)
            with mock.patch.object(archive.libc, 'fclonefileat', side_effect=clone_error(errno.EIO)):
                with self.assertRaises(OSError) as failure:
                    self.pack('clone-io-error', revision=commit)
                self.assertEqual(failure.exception.errno, errno.EIO)
                self.assertFalse((self.manifest.parent/'clone-io-error.json').exists())

            original = self.a.read_bytes()
            stamp = self.a.stat()

            def clone_result(donor, parent, name, flags):
                # Suitable bytes plus inherited attributes still cannot pass.
                fd = os.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600, dir_fd=parent)
                with os.fdopen(fd, 'wb') as file:
                    file.write(original)
                    file.flush()
                    archive._ok(archive.libc.fsetxattr(file.fileno(), b'crossing.unexpected', b'x', 1, 0, 0))
                return 0

            with mock.patch.object(archive.libc, 'fclonefileat', side_effect=clone_result):
                with self.assertRaisesRegex(ValueError, 'Unsafe Git clone'):
                    self.check()

            def duplicate(donor, parent, name, flags):
                os.link(self.a, name, dst_dir_fd=parent)
                return 0

            with mock.patch.object(archive.libc, 'fclonefileat', side_effect=duplicate):
                with self.assertRaisesRegex(ValueError, 'Unsafe file'):
                    self.check()
            self.assertEqual(self.a.stat().st_nlink, 1)
            self.assertEqual(self.a.stat().st_mode & 0o777, 0o751)

            def wrong_clone(source, path, row):
                path.write_bytes(b'wrong bytes')
                return True

            def stale_clone(source, path, row):
                path.write_bytes(original)
                source.write_bytes(b'drift')
                return True

            with mock.patch.object(archive, '_clone_git_source', side_effect=wrong_clone):
                with self.assertRaisesRegex(ValueError, 'Recovered file contents, paths or metadata differ'):
                    self.check()
            with mock.patch.object(archive, '_clone_git_source', side_effect=stale_clone):
                with self.assertRaisesRegex(ValueError, 'Source contents or metadata changed'):
                    self.check()
            self.a.write_bytes(original)
            os.utime(self.a, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
            self.assertEqual(self.check(), result)

            with mock.patch.object(archive, '_clone_git_source') as try_clone:
                self.assertEqual(self.restore(), result)
            try_clone.assert_not_called()
            self.assertEqual((self.dest/'run.sh').read_bytes(), self.a.read_bytes())
            self.assertEqual((self.dest/'changed').read_bytes(), b'new')
            with mock.patch.object(archive.ws, 'git', side_effect=[commit.encode(), b'']):
                with self.assertRaisesRegex(ValueError, 'Unretained Git commit'):
                    self.check()
            (repo/'objects'/oid[:2]/oid[2:]).rename(self.root/'unavailable')
            with self.assertRaisesRegex(ValueError, 'Missing Git blob'):
                self.check()

    def test_git_clone_keeps_separate_writable_file_when_supported(self):
        row = archive._scan(self.source)['files']['run.sh']
        cloned = self.root/'clone'
        if archive._clone_git_source(self.a, cloned, row):
            self.assertNotEqual(self.a.stat().st_ino, cloned.stat().st_ino)
            self.assertEqual(cloned.read_bytes(), self.a.read_bytes())
            cloned.write_bytes(b'changed clone')
            self.assertEqual(hashlib.sha256(self.a.read_bytes()).hexdigest(), self.digest)
        else:
            self.assertFalse(cloned.exists())


if __name__ == '__main__':
    unittest.main()
