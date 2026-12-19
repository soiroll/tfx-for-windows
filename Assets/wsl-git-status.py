"""Fixed WSL Git-status helper, embedded by the Windows application.

Only capture/branch inspect the host repository directly. Git runs in a new,
read-only bubblewrap namespace, using the exact configuration captured for
approval and a synthetic metadata directory that cannot redirect config reads.
"""

import base64
import contextlib
import ctypes
import errno
import fcntl
import hashlib
import json
import os
import re
import resource
import selectors
import signal
import stat
import struct
import subprocess
import sys
import time
import unicodedata

VERSION = "tfx-wsl-git-status-1"
MAX_CONFIG = 64 * 1024
MAX_BINARY = 128 * 1024 * 1024
MAX_OUTPUT = 8 * 1024 * 1024
TIMEOUT = 7.0
DIRECTORY = os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
PATH_FILE = os.O_PATH | os.O_NOFOLLOW | os.O_CLOEXEC


class Unavailable(Exception):
    pass


class TrustChanged(Exception):
    pass


def keep_fd(stack, fd):
    stack.callback(os.close, fd)
    return fd


def identity(fd):
    info = os.fstat(fd)
    return (info.st_dev, info.st_ino)


def mount_id(fd):
    with open(f"/proc/self/fdinfo/{fd}", "rb") as stream:
        for line in stream:
            if line.startswith(b"mnt_id:"):
                return int(line.split()[1])
    raise Unavailable()


def trusted(info):
    return info.st_uid == 0 and not info.st_mode & 0o022


def open_directory(stack, name, parent=None, system=False):
    fd = keep_fd(stack, os.open(name, DIRECTORY, dir_fd=parent))
    if system and not trusted(os.fstat(fd)):
        raise Unavailable()
    return fd


def open_file(stack, parent, name, system=False):
    pinned = keep_fd(stack, os.open(name, PATH_FILE, dir_fd=parent))
    info = os.fstat(pinned)
    # O_PATH permits validating the type before opening it for I/O. In
    # particular, a substituted FIFO or device must never be opened for read.
    if not stat.S_ISREG(info.st_mode) or (not system and info.st_nlink != 1):
        raise Unavailable()
    if system and not trusted(info):
        raise Unavailable()
    fd = keep_fd(stack, os.open(f"/proc/self/fd/{pinned}", os.O_RDONLY | os.O_CLOEXEC))
    if identity(pinned) != identity(fd):
        raise Unavailable()
    return fd


def exists(parent, name):
    try:
        os.stat(name, dir_fd=parent, follow_symlinks=False)
        return True
    except FileNotFoundError:
        return False


def read_file(fd, limit):
    initial = os.fstat(fd)
    if not 0 < initial.st_size <= limit:
        raise Unavailable()
    chunks = bytearray()
    while len(chunks) <= limit:
        part = os.pread(fd, min(65536, limit + 1 - len(chunks)), len(chunks))
        if not part:
            break
        chunks.extend(part)
    final = os.fstat(fd)
    if (len(chunks) != initial.st_size or len(chunks) > limit or
            initial.st_mtime_ns != final.st_mtime_ns or initial.st_ctime_ns != final.st_ctime_ns):
        raise Unavailable()
    return bytes(chunks)


def ensure_no_submounts(root):
    # A recursive bind includes nested mounts, including a bind of an external
    # directory on the same filesystem. Compare mount paths, not just st_dev.
    encoded = os.fsencode(root).rstrip(b"/") + b"/"
    with open("/proc/self/mountinfo", "rb") as stream:
        for line in stream:
            parts = line.split()
            if len(parts) < 6:
                raise Unavailable()
            path = re.sub(rb"\\([0-7]{3})", lambda m: bytes([int(m[1], 8)]), parts[4])
            if path.startswith(encoded):
                raise Unavailable()


def repository(stack, path):
    if (not path.startswith("/") or path.startswith("//") or
            len(os.fsencode(path)) > 4096 or path != os.path.normpath(path)):
        raise Unavailable()
    parts = path.split("/")[1:] if path != "/" else []
    if (not parts or parts[0] in {"mnt", "proc", "sys", "dev", "run", "boot", "etc", "usr", "bin", "sbin", "lib", "lib64"} or
            any(not part or part in {".", ".."} for part in parts)):
        raise Unavailable()
    current = open_directory(stack, "/")
    native_mount = mount_id(current)
    chain = [("/", current)]
    for part in parts:
        current = open_directory(stack, part, current)
        if mount_id(current) != native_mount:
            raise Unavailable()
        chain.append((os.path.join(chain[-1][0], part), current))
    for root, fd in reversed(chain):
        # A malformed or symlinked marker stops ancestor discovery.
        if exists(fd, ".git"):
            if root == "/":
                raise Unavailable()
            metadata = open_directory(stack, ".git", fd)
            if mount_id(metadata) != native_mount:
                raise Unavailable()
            ensure_no_submounts(root)
            return root, fd, metadata
    raise Unavailable()


def repo_file(stack, parent, name):
    fd = open_file(stack, parent, name)
    if mount_id(fd) != mount_id(parent):
        raise Unavailable()
    return fd


def repo_dir(stack, parent, name):
    fd = open_directory(stack, name, parent)
    if mount_id(fd) != mount_id(parent):
        raise Unavailable()
    return fd


def metadata_files(stack, metadata):
    for name in ("commondir", "config.worktree", "gitdir", "worktrees"):
        if exists(metadata, name):
            raise Unavailable()
    objects = repo_dir(stack, metadata, "objects")
    if exists(objects, "info"):
        info = repo_dir(stack, objects, "info")
        if exists(info, "alternates") or exists(info, "http-alternates"):
            raise Unavailable()
    files = {
        "HEAD": repo_file(stack, metadata, "HEAD"),
        "objects": objects,
        "refs": repo_dir(stack, metadata, "refs"),
    }
    for name in ("index", "packed-refs", "shallow"):
        if exists(metadata, name):
            files[name] = repo_file(stack, metadata, name)
    if exists(metadata, "info"):
        info = repo_dir(stack, metadata, "info")
        for name in ("exclude", "attributes"):
            if exists(info, name):
                files["info/" + name] = repo_file(stack, info, name)
    return files


def trusted_file(stack, path, allow_symlink=False):
    if allow_symlink:
        # Distro library/loader aliases are commonly root-owned symlinks. The
        # resolved object must still be in a root-owned, non-writable system tree.
        path = os.path.realpath(path, strict=True)
        if not path.startswith(("/usr/lib/", "/usr/lib64/", "/lib/", "/lib64/")):
            raise Unavailable()
    parent = open_directory(stack, "/", system=True)
    for part in path.split("/")[1:-1]:
        parent = open_directory(stack, part, parent, system=True)
    return open_file(stack, parent, path.rsplit("/", 1)[1], system=True)


def system_executable(stack, path):
    fd = trusted_file(stack, path)
    info = os.fstat(fd)
    if not info.st_mode & stat.S_IXUSR or info.st_mode & (stat.S_ISUID | stat.S_ISGID):
        raise Unavailable()
    return fd


def machine_id():
    try:
        with contextlib.ExitStack() as stack:
            return hashlib.sha256(read_file(trusted_file(stack, "/etc/machine-id"), 256)).hexdigest()
    except FileNotFoundError:
        return ""


def snapshot(stack, distro, path):
    root, root_fd, metadata = repository(stack, path)
    config_fd = repo_file(stack, metadata, "config")
    config = read_file(config_fd, MAX_CONFIG)
    config.decode("utf-8", errors="strict")
    files = metadata_files(stack, metadata)
    git = system_executable(stack, "/usr/bin/git")
    bwrap = system_executable(stack, "/usr/bin/bwrap")
    data = [VERSION, distro, os.getuid(), machine_id(), root,
            identity(root_fd), identity(metadata), identity(config_fd),
            hashlib.sha256(config).hexdigest(),
            hashlib.sha256(read_file(git, MAX_BINARY)).hexdigest(),
            hashlib.sha256(read_file(bwrap, MAX_BINARY)).hexdigest()]
    fingerprint = hashlib.sha256(json.dumps(data, ensure_ascii=True, separators=(",", ":")).encode()).hexdigest().upper()
    return root, fingerprint, config, root_fd, files, git, bwrap


def branch(path):
    with contextlib.ExitStack() as stack:
        root, root_fd, metadata = repository(stack, path)
        head = repo_file(stack, metadata, "HEAD")
        value = read_file(head, 4096)
        with contextlib.ExitStack() as check:
            check_root, check_fd, check_meta = repository(check, path)
            check_head = repo_file(check, check_meta, "HEAD")
            if (root != check_root or identity(root_fd) != identity(check_fd) or
                    identity(metadata) != identity(check_meta) or identity(head) != identity(check_head) or
                    value != read_file(check_head, 4096)):
                raise Unavailable()
    text = value.decode("utf-8", errors="strict").rstrip("\r\n")
    prefix = "ref: refs/heads/"
    if text.startswith(prefix):
        name = text[len(prefix):]
        if name and not any(c.isspace() or unicodedata.category(c) in {"Cc", "Cf"} for c in name):
            return name
    elif re.fullmatch(r"(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})", text):
        return "HEAD (" + text[:7] + ")"
    raise Unavailable()


def elf_dependencies(fd):
    # Only native little-endian ELF64 glibc executables are supported. Inspect
    # ELF metadata directly; ldd may execute a program before it is sandboxed.
    header = os.pread(fd, 64, 0)
    if len(header) != 64 or header[:6] != b"\x7fELF\x02\x01":
        raise Unavailable()
    machine = struct.unpack_from("<H", header, 18)[0]
    expected_machine = {"x86_64": 62, "aarch64": 183}.get(os.uname().machine)
    if machine != expected_machine:
        raise Unavailable()
    start = struct.unpack_from("<Q", header, 32)[0]
    size, count = struct.unpack_from("<HH", header, 54)
    if size != 56 or not 0 < count < 256:
        raise Unavailable()
    programs = os.pread(fd, size * count, start)
    if len(programs) != size * count:
        raise Unavailable()
    loads, dynamic, interpreter = [], None, None
    for index in range(count):
        kind, _, offset, address, _, length, _, _ = struct.unpack_from("<IIQQQQQQ", programs, index * size)
        if kind == 1:  # PT_LOAD
            loads.append((address, offset, length))
        elif kind == 2:  # PT_DYNAMIC
            if length > 65536 or length % 16:
                raise Unavailable()
            dynamic = os.pread(fd, length, offset)
        elif kind == 3:  # PT_INTERP
            if not 0 < length <= 256:
                raise Unavailable()
            raw = os.pread(fd, length, offset)
            if not raw.endswith(b"\0") or b"\0" in raw[:-1]:
                raise Unavailable()
            interpreter = raw[:-1].decode("ascii")
    if dynamic is None or len(dynamic) % 16:
        raise Unavailable()
    names, strings, string_size = [], None, None
    for tag, value in struct.iter_unpack("<QQ", dynamic):
        if tag == 0:
            break
        if tag == 1:
            names.append(value)
        elif tag == 5:
            strings = value
        elif tag == 10:
            string_size = value
        elif tag in (15, 29, 0x7FFFFFFD, 0x7FFFFFFF):  # RPATH/RUNPATH/AUXILIARY/FILTER
            raise Unavailable()
    if strings is None or string_size is None or not 0 < string_size <= 4 * 1024 * 1024:
        raise Unavailable()
    for address, offset, length in loads:
        if address <= strings and strings + string_size <= address + length:
            table = os.pread(fd, string_size, offset + strings - address)
            if len(table) != string_size:
                raise Unavailable()
            break
    else:
        raise Unavailable()
    result = []
    for name in names:
        end = table.find(b"\0", name)
        if end < 0:
            raise Unavailable()
        value = table[name:end].decode("ascii")
        if not re.fullmatch(r"[A-Za-z0-9_.+-]+\.so(?:\.[A-Za-z0-9_.+-]+)?", value):
            raise Unavailable()
        result.append(value)
    return interpreter, result


def runtime(stack, git):
    architecture = os.uname().machine
    loader_name = {"x86_64": "ld-linux-x86-64.so.2", "aarch64": "ld-linux-aarch64.so.1"}.get(architecture)
    if loader_name is None:
        raise Unavailable()
    directories = (f"/usr/lib/{architecture}-linux-gnu", "/usr/lib64", "/usr/lib")
    interpreter, pending = elf_dependencies(git)
    if interpreter not in {"/lib/" + loader_name, "/lib64/" + loader_name,
                           "/lib/" + architecture + "-linux-gnu/" + loader_name}:
        raise Unavailable()
    loader = trusted_file(stack, interpreter, allow_symlink=True)
    files = {interpreter: loader, "/runtime/" + loader_name: keep_fd(stack, os.dup(loader))}
    resolved = {loader_name}
    while pending:
        name = pending.pop()
        if name in resolved:
            continue
        if len(resolved) >= 64:
            raise Unavailable()
        for directory in directories:
            try:
                library = trusted_file(stack, directory + "/" + name, allow_symlink=True)
                break
            except FileNotFoundError:
                continue
        else:
            raise Unavailable()
        files["/runtime/" + name] = library
        resolved.add(name)
        _, dependencies = elf_dependencies(library)
        pending.extend(dependencies)
    return files


def sealed_data(stack, name, data=None):
    fd = keep_fd(stack, os.memfd_create(name, os.MFD_CLOEXEC | os.MFD_ALLOW_SEALING))
    if data is not None:
        view = memoryview(data)
        while view:
            view = view[os.write(fd, view):]
        seal(fd)
    return fd


def seal(fd):
    fcntl.fcntl(fd, fcntl.F_ADD_SEALS, fcntl.F_SEAL_SEAL | fcntl.F_SEAL_SHRINK |
                fcntl.F_SEAL_GROW | fcntl.F_SEAL_WRITE)
    os.lseek(fd, 0, os.SEEK_SET)


def seccomp_filter(stack):
    # Default deny, native architecture only. Process creation, networking,
    # ioctl, mount/user namespace changes, io_uring, ptrace and kernel keyrings
    # are absent. execve is needed by bubblewrap for the initial Git exec.
    for directory in (f"/usr/lib/{os.uname().machine}-linux-gnu", "/usr/lib64", "/usr/lib"):
        try:
            library = trusted_file(stack, directory + "/libseccomp.so.2", allow_symlink=True)
            break
        except FileNotFoundError:
            continue
    else:
        raise Unavailable()
    seccomp = ctypes.CDLL(f"/proc/self/fd/{library}")
    seccomp.seccomp_init.argtypes = [ctypes.c_uint32]
    seccomp.seccomp_init.restype = ctypes.c_void_p
    seccomp.seccomp_release.argtypes = [ctypes.c_void_p]
    seccomp.seccomp_syscall_resolve_name.argtypes = [ctypes.c_char_p]
    seccomp.seccomp_syscall_resolve_name.restype = ctypes.c_int
    seccomp.seccomp_rule_add.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_int, ctypes.c_uint]
    seccomp.seccomp_rule_add.restype = ctypes.c_int
    seccomp.seccomp_export_bpf.argtypes = [ctypes.c_void_p, ctypes.c_int]
    seccomp.seccomp_export_bpf.restype = ctypes.c_int
    context = seccomp.seccomp_init(0x00050000 | errno.EPERM)
    if not context:
        raise Unavailable()
    try:
        allowed = """
            execve exit exit_group read readv pread64 write writev close close_range
            open openat lseek fcntl dup dup2 dup3 stat lstat fstat newfstatat statx
            access faccessat faccessat2 readlink readlinkat getdents64 getcwd chdir fchdir
            statfs fstatfs fadvise64 mmap mprotect munmap mremap brk madvise
            arch_prctl set_tid_address set_robust_list rseq futex
            rt_sigaction rt_sigprocmask rt_sigreturn sigaltstack
            getuid geteuid getgid getegid getpid gettid getppid uname sysinfo
            sched_getaffinity sched_yield getcpu clock_gettime gettimeofday getrandom
            getrlimit prlimit64 getrusage umask poll ppoll select pselect6
            pipe pipe2 nanosleep clock_nanosleep restart_syscall prctl wait4 waitid
        """.split()
        for name in allowed:
            number = seccomp.seccomp_syscall_resolve_name(name.encode("ascii"))
            if number >= 0 and seccomp.seccomp_rule_add(context, 0x7FFF0000, number, 0) != 0:
                raise Unavailable()
        fd = sealed_data(stack, "tfx-seccomp")
        if seccomp.seccomp_export_bpf(context, fd) != 0:
            raise Unavailable()
        seal(fd)
        return fd
    finally:
        seccomp.seccomp_release(context)


def child_limits():
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    resource.setrlimit(resource.RLIMIT_AS, (512 * 1024 * 1024, 512 * 1024 * 1024))
    resource.setrlimit(resource.RLIMIT_CPU, (5, 5))
    resource.setrlimit(resource.RLIMIT_FSIZE, (MAX_OUTPUT, MAX_OUTPUT))


def bounded_process(command, fds, deadline):
    with subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, env={"PATH": "/usr/bin", "LC_ALL": "C"}, cwd="/",
                          pass_fds=tuple(fds), start_new_session=True, preexec_fn=child_limits) as process:
        try:
            output = bytearray()
            with selectors.DefaultSelector() as selector:
                selector.register(process.stdout, selectors.EVENT_READ)
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0 or not selector.select(remaining):
                        raise Unavailable()
                    chunk = os.read(process.stdout.fileno(), 65536)
                    if not chunk:
                        break
                    if len(output) + len(chunk) > MAX_OUTPUT:
                        raise Unavailable()
                    output.extend(chunk)
            if process.wait(timeout=max(0, deadline - time.monotonic())) != 0:
                raise Unavailable()
            raw = bytes(output)
            raw.decode("utf-8", errors="strict")
            return raw
        finally:
            if process.poll() is None:
                # Killing bubblewrap's outer process tears down its PID namespace;
                # --die-with-parent also protects against launcher termination.
                with contextlib.suppress(ProcessLookupError):
                    os.killpg(process.pid, signal.SIGKILL)


def sandbox(stack, candidate, distro, path, deadline):
    root, _, config, root_fd, files, git, bwrap = candidate
    runtime_files = runtime(stack, git)
    config_data = sealed_data(stack, "tfx-config", config)
    filter_fd = seccomp_filter(stack)
    # Git opens /dev/null read-write even with no pager or child process.
    # Expose only the standard null device, not the host /dev tree.
    null = os.stat("/dev/null", follow_symlinks=False)
    if not stat.S_ISCHR(null.st_mode) or (os.major(null.st_rdev), os.minor(null.st_rdev)) != (1, 3):
        raise Unavailable()
    command = [f"/proc/self/fd/{bwrap}", "--unshare-user", "--unshare-pid", "--unshare-net",
               "--unshare-ipc", "--unshare-uts", "--disable-userns", "--die-with-parent",
               "--new-session", "--cap-drop", "ALL", "--clearenv",
               "--dir", "/repo", "--dir", "/metadata", "--dir", "/metadata/info",
               "--dir", "/runtime", "--dir", "/usr/bin",
               "--dev-bind", "/dev/null", "/dev/null"]
    fds = {bwrap, config_data, filter_fd}
    sources = {"/repo": root_fd, "/usr/bin/git": git}
    sources.update({"/metadata/" + name: fd for name, fd in files.items()})
    sources.update(runtime_files)
    for target, fd in sources.items():
        fds.add(fd)
        command.extend(["--ro-bind-fd", str(fd), target])
    command.extend(["--ro-bind-data", str(config_data), "/metadata/config"])
    for name, value in {
        "LC_ALL": "C.UTF-8", "LD_LIBRARY_PATH": "/runtime", "HOME": "/nonexistent",
        "PATH": "/nonexistent", "GIT_EXEC_PATH": "/nonexistent", "GIT_CONFIG_NOSYSTEM": "1",
        "GIT_CONFIG_GLOBAL": "/nonexistent", "GIT_COMMON_DIR": "/metadata",
        "GIT_TERMINAL_PROMPT": "0", "GIT_NO_LAZY_FETCH": "1", "GIT_ATTR_NOSYSTEM": "1",
        "GIT_OPTIONAL_LOCKS": "0"
    }.items():
        command.extend(["--setenv", name, value])
    command.extend(["--remount-ro", "/", "--chdir", "/repo", "--seccomp", str(filter_fd), "--",
                    "/usr/bin/git", "--git-dir=/metadata", "--work-tree=/repo", "--no-pager",
                    "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/nonexistent",
                    "-c", "protocol.allow=never", "-c", "submodule.recurse=false",
                    "-c", "core.attributesFile=/nonexistent", "-c", "core.excludesFile=/nonexistent",
                    "-c", "core.preloadindex=false", "-c", "index.threads=1", "-c", "pack.threads=1",
                    "-c", "core.quotepath=off", "status", "--porcelain=v2", "-z", "--branch",
                    "--untracked-files=all", "--no-renames", "--ignore-submodules=all"])
    with contextlib.ExitStack() as check:
        checked_snapshot(check, distro, path, candidate[1])
    ensure_no_submounts(root)
    return bounded_process(command, fds, deadline)


def checked_snapshot(stack, distro, path, expected):
    try:
        candidate = snapshot(stack, distro, path)
    except (Unavailable, OSError, UnicodeError) as error:
        raise TrustChanged() from error
    if candidate[1] != expected:
        raise TrustChanged()
    return candidate


def timed_out(*_):
    raise Unavailable()


def main():
    if os.getuid() == 0 or os.getuid() != os.geteuid() or len(sys.argv) not in (4, 5):
        raise Unavailable()
    mode, distro, path = sys.argv[1:4]
    if not re.fullmatch(r"[A-Za-z0-9_.-]+", distro) or distro.startswith("-"):
        raise Unavailable()
    deadline = time.monotonic() + TIMEOUT
    signal.signal(signal.SIGALRM, timed_out)
    signal.setitimer(signal.ITIMER_REAL, TIMEOUT)
    if mode == "branch" and len(sys.argv) == 4:
        sys.stdout.buffer.write(branch(path).encode("utf-8"))
        return
    with contextlib.ExitStack() as stack:
        if mode == "capture" and len(sys.argv) == 4:
            candidate = snapshot(stack, distro, path)
            with contextlib.ExitStack() as check:
                checked_snapshot(check, distro, path, candidate[1])
            root, fingerprint, config = candidate[:3]
            result = {"root": root, "fingerprint": fingerprint,
                      "configBase64": base64.b64encode(config).decode("ascii")}
            sys.stdout.buffer.write(json.dumps(result, ensure_ascii=True, separators=(",", ":")).encode("ascii"))
        elif mode == "status" and len(sys.argv) == 5 and re.fullmatch(r"[A-F0-9]{64}", sys.argv[4]):
            expected = sys.argv[4]
            candidate = checked_snapshot(stack, distro, path, expected)
            try:
                output = sandbox(stack, candidate, distro, path, deadline)
            finally:
                with contextlib.ExitStack() as check:
                    checked_snapshot(check, distro, path, expected)
            sys.stdout.buffer.write(output)
        else:
            raise Unavailable()


if __name__ == "__main__":
    try:
        main()
    except TrustChanged:
        sys.exit(3)
    except (Unavailable, OSError, ValueError, UnicodeError, subprocess.SubprocessError, struct.error):
        sys.exit(1)
