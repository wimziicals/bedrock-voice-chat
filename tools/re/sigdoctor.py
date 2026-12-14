"""sigdoctor - check every version-sensitive value in the client against a Minecraft.Windows.exe.

Reads the signatures (`const string Sig* = "..."`) and hardcoded RVAs (`const long *Rva = 0x...`)
straight out of BedrockVoiceChat.Client/*.cs, so it never drifts from the code, then reports
for the given exe:
  - how many times each signature matches in .text (exactly 1 is what the client needs)
  - where the winMain RIP-relative slot resolves to
  - whether each hardcoded RVA still lands on a function start (and what the code there looks like)

Extra modes for targeted RE:
  --find "48 8B ? ? 00"   list every .text match of an IDA-style pattern, with disassembly
  --disasm 0x1234ABC      disassemble at an RVA

Usage (from tools/re):
  .venv\\Scripts\\python.exe -I sigdoctor.py bin\\client-1.26.70.3\\Minecraft.Windows.exe
"""

import argparse
import os
import re
import sys

import capstone
import lief

HERE = os.path.dirname(os.path.abspath(__file__))
CLIENT_SRC = os.path.normpath(os.path.join(HERE, "..", "..", "BedrockVoiceChat.Client"))


class Image:
    def __init__(self, path):
        self.path = path
        self.pe = lief.PE.parse(path)
        if self.pe is None:
            raise SystemExit(f"not a PE: {path}")
        with open(path, "rb") as f:
            self.data = f.read()
        text = self.pe.get_section(".text")
        self.text_rva = text.virtual_address
        self.text_off = text.pointerto_raw_data
        self.text_size = min(text.virtual_size, text.sizeof_raw_data)
        self.text = self.data[self.text_off:self.text_off + self.text_size]
        self.md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
        self.md.detail = False

    def rva_to_off(self, rva):
        for s in self.pe.sections:
            if s.virtual_address <= rva < s.virtual_address + max(s.virtual_size, s.sizeof_raw_data):
                return rva - s.virtual_address + s.pointerto_raw_data
        return None

    def read(self, rva, n):
        off = self.rva_to_off(rva)
        return None if off is None else self.data[off:off + n]

    def in_text(self, rva):
        return self.text_rva <= rva < self.text_rva + self.text_size

    def find(self, sig, limit=64):
        rx = compile_sig(sig)
        out = []
        for m in rx.finditer(self.text):
            out.append(self.text_rva + m.start())
            if len(out) >= limit:
                break
        return out

    def disasm(self, rva, count=12):
        code = self.read(rva, count * 15)
        if code is None:
            return ["  <unmapped>"]
        lines = []
        for i, ins in enumerate(self.md.disasm(code, rva)):
            if i >= count:
                break
            lines.append(f"  {ins.address:#010x}: {ins.bytes.hex(' '):<32} {ins.mnemonic} {ins.op_str}")
        return lines

    def looks_like_func_start(self, rva):
        prev = self.read(rva - 1, 1)
        return prev is not None and prev[0] in (0xCC, 0xC3, 0x90)


def compile_sig(sig):
    parts = []
    for t in sig.split():
        if t in ("?", "??"):
            parts.append(b".")
        else:
            parts.append(re.escape(bytes([int(t, 16)])))
    return re.compile(b"".join(parts), re.S)


def scan_source():
    sigs, rvas = {}, {}
    sig_rx = re.compile(r'const\s+string\s+(Sig\w+)\s*=\s*"([0-9A-Fa-f? ]+)"')
    rva_rx = re.compile(r'const\s+long\s+(\w+Rva)\s*=\s*(0x[0-9A-Fa-f]+)')
    for name in sorted(os.listdir(CLIENT_SRC)):
        if not name.endswith(".cs"):
            continue
        src = open(os.path.join(CLIENT_SRC, name), encoding="utf-8").read()
        for m in sig_rx.finditer(src):
            sigs[m.group(1)] = (m.group(2), name)
        for m in rva_rx.finditer(src):
            rvas[m.group(1)] = (int(m.group(2), 16), name)
    return sigs, rvas


def report(img):
    sigs, rvas = scan_source()
    print(f"exe   : {img.path}")
    print(f"size  : {len(img.data):,} bytes   .text rva {img.text_rva:#x} size {img.text_size:#x}")
    try:
        print(f"ver   : {img.pe.resources_manager.version[0].file_info.file_version if img.pe.resources_manager.version else '?'}")
    except Exception:
        pass
    print()

    print("== signatures ==")
    bad = 0
    for name, (sig, src) in sigs.items():
        hits = img.find(sig)
        # *Body signatures are only matched against vtable slots, so several hits in .text are fine.
        multi_ok = name.endswith("Body") and len(hits) > 1
        status = "OK  " if len(hits) == 1 else ("MISS" if not hits else ("OK* " if multi_ok else "MULTI"))
        if len(hits) != 1 and not multi_ok:
            bad += 1
        shown = ", ".join(f"{h:#x}" for h in hits[:4])
        print(f"  [{status}] {name:<22} {len(hits):>3} hit(s) {shown}   ({src})")
        if name == "SigWinMain" and len(hits) == 1:
            insn = hits[0]
            disp = int.from_bytes(img.read(insn + 3, 4), "little", signed=True)
            slot = insn + 7 + disp
            print(f"         winMain global slot rva {slot:#x}")
    print()

    print("== hardcoded RVAs (these never survive an update; replace with signatures) ==")
    for name, (rva, src) in rvas.items():
        fs = img.looks_like_func_start(rva) and img.in_text(rva)
        print(f"  {name:<22} {rva:#x}  func-start={'yes' if fs else 'NO'}   ({src})")
        for line in img.disasm(rva, 6):
            print("    " + line)
    print()
    print(f"summary: {bad} signature(s) need attention, {len(rvas)} hardcoded RVA(s) to replace")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("--find", help="IDA-style pattern to list (with disassembly)")
    ap.add_argument("--disasm", help="RVA to disassemble")
    ap.add_argument("-n", type=int, default=12, help="instructions to show")
    ap.add_argument("--limit", type=int, default=16)
    a = ap.parse_args()
    img = Image(a.exe)
    if a.find:
        hits = img.find(a.find, a.limit)
        print(f"{len(hits)} hit(s) (limit {a.limit})")
        for h in hits:
            print(f"-- {h:#x}  func-start={'yes' if img.looks_like_func_start(h) else 'no'}")
            print("\n".join(img.disasm(h, a.n)))
    elif a.disasm:
        print("\n".join(img.disasm(int(a.disasm, 16), a.n)))
    else:
        report(img)


if __name__ == "__main__":
    main()
