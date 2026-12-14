"""memprobe - read-only, out-of-process memory reader for a running Minecraft.Windows.exe.

Opens the game with PROCESS_VM_READ | PROCESS_QUERY_INFORMATION only (no writes, no injection)
so offsets can be explored live without rebuilding the mod. Import it, or run a probe script:

  .venv\\Scripts\\python.exe -I memprobe.py chain
"""

import ctypes
import ctypes.wintypes as wt
import struct
import sys

PROCESS_VM_READ = 0x0010
PROCESS_QUERY_INFORMATION = 0x0400
k32 = ctypes.WinDLL("kernel32", use_last_error=True)
psapi = ctypes.WinDLL("psapi", use_last_error=True)


class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_uint64), ("AllocationBase", ctypes.c_uint64),
                ("AllocationProtect", wt.DWORD), ("_a1", wt.DWORD), ("RegionSize", ctypes.c_uint64),
                ("State", wt.DWORD), ("Protect", wt.DWORD), ("Type", wt.DWORD), ("_a2", wt.DWORD)]


class MODINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wt.DWORD), ("EntryPoint", ctypes.c_void_p)]


def find_pid(name="Minecraft.Windows.exe"):
    arr = (wt.DWORD * 4096)()
    needed = wt.DWORD()
    psapi.EnumProcesses(arr, ctypes.sizeof(arr), ctypes.byref(needed))
    for pid in arr[:needed.value // 4]:
        h = k32.OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, False, pid)
        if not h:
            continue
        buf = ctypes.create_unicode_buffer(260)
        n = psapi.GetModuleBaseNameW(h, None, buf, 260)
        k32.CloseHandle(h)
        if n and buf.value.lower() == name.lower():
            return pid
    return None


class Proc:
    def __init__(self, name="Minecraft.Windows.exe"):
        pid = find_pid(name)
        if pid is None:
            raise SystemExit(f"{name} not running")
        self.pid = pid
        self.h = k32.OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, False, pid)
        if not self.h:
            raise SystemExit(f"OpenProcess failed: {ctypes.get_last_error()}")
        mods = (ctypes.c_void_p * 1024)()
        needed = wt.DWORD()
        psapi.EnumProcessModulesEx(self.h, mods, ctypes.sizeof(mods), ctypes.byref(needed), 3)
        mi = MODINFO()
        psapi.GetModuleInformation(self.h, ctypes.c_void_p(mods[0]), ctypes.byref(mi), ctypes.sizeof(mi))
        self.base = mi.lpBaseOfDll
        self.size = mi.SizeOfImage

    def read(self, addr, n):
        if addr is None or addr < 0x10000 or addr > 0x7FFFFFFFFFFF:
            return None
        buf = ctypes.create_string_buffer(n)
        got = ctypes.c_size_t()
        ok = k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, n, ctypes.byref(got))
        return buf.raw[:got.value] if ok and got.value == n else None

    def ptr(self, addr):
        b = self.read(addr, 8)
        return struct.unpack("<Q", b)[0] if b else None

    def u32(self, addr):
        b = self.read(addr, 4)
        return struct.unpack("<I", b)[0] if b else None

    def f3(self, addr):
        b = self.read(addr, 12)
        return struct.unpack("<3f", b) if b else None

    def in_mod(self, v):
        return v is not None and self.base <= v < self.base + self.size

    def vt(self, obj):
        v = self.ptr(obj) if obj else None
        return v - self.base if self.in_mod(v) else None

    def vts(self, obj):
        r = self.vt(obj)
        return f"[vt 0x{r:X}]" if r is not None else ""

    def string(self, addr, maxlen=96):
        b = self.read(addr, 0x20)
        if not b:
            return None
        size, cap = struct.unpack("<QQ", b[16:32])
        if size < 1 or size > maxlen or cap < size or cap > 0x10000 or (cap < 15):
            return None
        data = b[:size] if cap == 15 else self.read(struct.unpack("<Q", b[:8])[0], size)
        if not data or any(c < 0x20 or c > 0x7E for c in data):
            return None
        return data.decode("ascii")

    def ptrs(self, obj, frm, to, only_vt=True):
        out = []
        for off in range(frm, to, 8):
            v = self.ptr(obj + off)
            if v and (not only_vt or self.vt(v) is not None):
                out.append((off, v))
        return out

    def strings(self, obj, frm, to):
        out = []
        for off in range(frm, to, 8):
            s = self.string(obj + off)
            if s:
                out.append((off, s))
        return out


if __name__ == "__main__":
    p = Proc()
    print(f"pid {p.pid} base 0x{p.base:X} size 0x{p.size:X}")
