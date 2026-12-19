"""Guest-side regression tests. Run on a non-root WSL2 Linux account."""
import contextlib
import ctypes
import errno
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import socket
import sys
import tempfile
import unittest
from unittest.mock import patch

HELPER = Path(__file__).resolve().parents[1] / "Assets" / "wsl-git-status.py"
SPEC = importlib.util.spec_from_file_location("wsl_git_status", HELPER)
helper = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(helper)

CONFIG = "[core]\nrepositoryformatversion = 0\nfilemode = true\nbare = false\n"


class RepositoryTests(unittest.TestCase):
    def setUp(self):
        fixture = tempfile.TemporaryDirectory(prefix="tfx-wsl-git-")
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name) / "repo"
        self.root.mkdir()
        self.metadata = self.root / ".git"
        self.metadata.mkdir()
        (self.metadata / "objects").mkdir()
        (self.metadata / "refs").mkdir()
        (self.metadata / "HEAD").write_text("ref: refs/heads/main\n")
        (self.metadata / "config").write_text(CONFIG)

    def test_branch_discovery_and_detached_head(self):
        # The test runner may bind-mount /tmp separately. Mock only mount
        # identity to exercise metadata handling independently of topology.
        with patch.object(helper, "mount_id", return_value=1):
            child = self.root / "child"
            child.mkdir()
            self.assertEqual("main", helper.branch(str(child)))
            (self.metadata / "HEAD").write_text("0123456789abcdef0123456789abcdef01234567\n")
            self.assertEqual("HEAD (0123456)", helper.branch(str(child)))

    def test_branch_rejects_symlink_and_nested_git_pointer(self):
        with patch.object(helper, "mount_id", return_value=1):
            child = self.root / "child"
            child.mkdir()
            (child / ".git").write_text("gitdir: ../.git\n")
            with self.assertRaises(OSError):
                helper.branch(str(child))
            target = self.root / "other-head"
            target.write_text("ref: refs/heads/other\n")
            (self.metadata / "HEAD").unlink()
            (self.metadata / "HEAD").symlink_to(target)
            with self.assertRaises(helper.Unavailable):
                helper.branch(str(self.root))

    def test_metadata_rejects_alternates_and_fifo(self):
        with patch.object(helper, "mount_id", return_value=1):
            info = self.metadata / "objects" / "info"
            info.mkdir()
            (info / "alternates").write_text("/outside\n")
            with contextlib.ExitStack() as stack:
                _, _, metadata = helper.repository(stack, str(self.root))
                with self.assertRaises(helper.Unavailable):
                    helper.metadata_files(stack, metadata)
            (info / "alternates").unlink()
            os.mkfifo(self.metadata / "index")
            with contextlib.ExitStack() as stack:
                _, _, metadata = helper.repository(stack, str(self.root))
                with self.assertRaises(helper.Unavailable):
                    helper.metadata_files(stack, metadata)

    def test_real_capture_status_and_config_revocation(self):
        with contextlib.ExitStack() as stack:
            root = helper.open_directory(stack, "/")
            fixture = helper.open_directory(stack, str(self.root))
            if os.getuid() == 0 or not helper.trusted(os.fstat(root)) or helper.mount_id(root) != helper.mount_id(fixture):
                self.skipTest("requires native WSL root filesystem and an ordinary non-root account")
        if not all(Path(path).is_file() for path in ("/usr/bin/git", "/usr/bin/bwrap")):
            self.skipTest("system Git and bubblewrap required")

        def run(mode, *args):
            return subprocess.run([sys.executable, "-I", "-S", str(HELPER), mode, "test",
                                   str(self.root), *args], capture_output=True, timeout=12)

        branch = run("branch")
        self.assertEqual((0, b"main"), (branch.returncode, branch.stdout))
        capture = run("capture")
        self.assertEqual(0, capture.returncode, capture.stderr)
        approved = json.loads(capture.stdout)
        self.assertEqual(str(self.root), approved["root"])
        child = self.root / "nested"
        child.mkdir()
        (child / "new.txt").write_text("new\n")
        # Create an index in the disposable repository, with no inherited Git
        # config or hooks. The sandbox must handle staged and unstaged changes.
        staged = self.root / "staged.txt"
        staged.write_text("initial\n")
        subprocess.run(["/usr/bin/git", "--git-dir=" + str(self.metadata),
                        "--work-tree=" + str(self.root), "-c", "core.hooksPath=/nonexistent",
                        "add", "--", "staged.txt"], cwd=self.root,
                       env={"PATH": "/usr/bin", "GIT_CONFIG_NOSYSTEM": "1",
                            "GIT_CONFIG_GLOBAL": "/dev/null", "HOME": "/nonexistent"},
                       check=True, capture_output=True, timeout=10)
        staged.write_text("modified\n")

        # The actual sandbox must work on supported systems. An explicit
        # namespace capability probe distinguishes unavailable environments.
        probe = subprocess.run(["/usr/bin/bwrap", "--unshare-user", "--unshare-pid",
                                "--unshare-net", "--disable-userns", "--ro-bind", "/usr", "/usr",
                                "--ro-bind", "/lib", "/lib", "--ro-bind-try", "/lib64", "/lib64",
                                "--", "/usr/bin/true"], capture_output=True, timeout=10)
        status = run("status", approved["fingerprint"])
        if probe.returncode == 0:
            self.assertEqual(0, status.returncode, status.stderr)
            self.assertIn(b"# branch.head main\0", status.stdout)
            self.assertIn(b"? nested/new.txt\0", status.stdout)
            self.assertTrue(any(record.startswith(b"1 AM ") and record.endswith(b" staged.txt")
                                for record in status.stdout.split(b"\0")), status.stdout)
        else:
            self.assertNotEqual(0, status.returncode)
            self.assertEqual(b"", status.stdout)

        (self.metadata / "config").write_text(CONFIG + "[user]\nname = changed\n")
        changed = run("status", approved["fingerprint"])
        self.assertEqual((3, b""), (changed.returncode, changed.stdout))
        if probe.returncode != 0:
            self.skipTest("capture/revocation and fail-closed checked; user namespace unavailable: " +
                          probe.stderr.decode(errors="replace").strip())


class SeccompTests(unittest.TestCase):
    def test_native_filter_denies_network_process_creation_and_io_uring(self):
        if os.getuid() == 0 or not helper.trusted(os.stat("/")):
            self.skipTest("requires trusted system libseccomp")
        with contextlib.ExitStack() as stack:
            fd = helper.seccomp_filter(stack)
            raw = os.read(fd, 65536)
            self.assertGreater(len(raw), 0)
            self.assertEqual(0, len(raw) % 8)

            class SockFilter(ctypes.Structure):
                _fields_ = [("code", ctypes.c_ushort), ("jt", ctypes.c_ubyte),
                            ("jf", ctypes.c_ubyte), ("k", ctypes.c_uint32)]

            class SockFprog(ctypes.Structure):
                _fields_ = [("length", ctypes.c_ushort),
                            ("filter", ctypes.POINTER(SockFilter))]

            filters = (SockFilter * (len(raw) // 8)).from_buffer_copy(raw)
            program = SockFprog(len(filters), filters)
            libc = ctypes.CDLL(None, use_errno=True)
            pid = os.fork()
            if pid == 0:
                # Install the exact BPF exported for bubblewrap in a disposable
                # child, after Python has loaded its runtime.
                if libc.prctl(38, 1, 0, 0, 0) or libc.prctl(22, 2, ctypes.byref(program), 0, 0):
                    os._exit(10)
                for family in (socket.AF_INET, socket.AF_UNIX, getattr(socket, "AF_VSOCK", 40)):
                    try:
                        sock = socket.socket(family)
                    except OSError as error:
                        if error.errno != errno.EPERM:
                            os._exit(11)
                    else:
                        sock.close()
                        os._exit(12)
                try:
                    child = os.fork()
                except OSError as error:
                    if error.errno != errno.EPERM:
                        os._exit(13)
                else:
                    if child == 0:
                        os._exit(0)
                    os.waitpid(child, 0)
                    os._exit(14)
                # io_uring_setup is syscall 425 on the supported native ABIs.
                if os.uname().machine in ("x86_64", "aarch64"):
                    if libc.syscall(425, 0, 0) != -1 or ctypes.get_errno() != errno.EPERM:
                        os._exit(15)
                os._exit(0)
            _, status = os.waitpid(pid, 0)
            self.assertEqual(0, os.waitstatus_to_exitcode(status))


if __name__ == "__main__":
    unittest.main()
