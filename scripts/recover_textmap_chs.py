"""Recover requested CN 7.2 TextMap strings from raw language shards (Python 3.10+)."""

import argparse
from collections import defaultdict
import glob
import json
from pathlib import Path
import re
import struct


UINT32 = 0xFFFFFFFF


def word(data, pos):
    return struct.unpack_from("<I", data, pos)[0]


def count(data, pos):
    return ((word(data, pos) - 0x3EF24831) & UINT32) ^ 0x19A


def load_shards(location):
    files = Path(location).rglob("*") if Path(location).is_dir() else map(Path, glob.iglob(location))
    shards = {}
    for path in files:
        if not path.is_file() or not 24 <= path.stat().st_size <= 8 * 1024 * 1024:
            continue
        data = path.read_bytes()
        unique = count(data, 0)
        if not 2 <= unique <= 8192:
            continue
        limit = min(512, (len(data) - 8 - unique * 6) // 8)
        ends = [len(data) - 4 - 8 * n for n in range(1, limit + 1)
                if count(data, len(data) - 4 - 8 * n) == n]
        if len(ends) != 1:
            continue
        first_hash = ((word(data, 4) ^ 0x40FAC2B2) - 0x668B22B5) & UINT32
        shard = first_hash % 512
        if shard in shards:
            raise ValueError(f"Duplicate shard {shard}. Select a single language and volume.")
        shards[shard] = (path, data, first_hash, unique, ends[0])
    if not shards:
        raise ValueError(f"No raw CN 7.2 TextMap shards found in {location}")
    return shards


def fit_hash_transform(pairs):
    # At each bit width, solve encoded = (hash + add) XOR xor. Keep only
    # possibilities that satisfy every observed Traditional-language shard.
    options = [0]
    first, encoded = pairs[0]
    for bit in range(32):
        high = 1 << bit
        mask = 2 * high - 1
        kept = []
        for low in options:
            for add in (low, low + high):
                xor = (first + add) ^ encoded
                if all((((h + add) ^ xor ^ v) & mask) == 0 for h, v in pairs):
                    kept.append(add)
        if not kept or len(kept) > 64:
            return None
        options = kept
    add = options[0]
    return add, ((first + add) ^ encoded) & UINT32


def calibrate(traditional, reference, targets):
    groups = defaultdict(list)
    for h, text in reference.items():
        groups[h % 512].append((h, text))
    observations = defaultdict(list)
    shared_masks = {}
    for shard, (path, data, first, unique, end) in traditional.items():
        rows = groups[shard]
        if not rows or rows[0][0] != first:
            raise ValueError(f"Traditional reference and raw volume disagree at {path}")
        seen = set()
        pos = 4
        ordinal = 0
        for h, text in rows:
            if text in seen:
                continue
            seen.add(text)
            plain = text.encode()
            stop = pos + 6 + len(plain)
            if ordinal == unique or stop > end:
                break
            wire = data[pos + 6:stop]
            key = bytes(a ^ b for a, b in zip(wire[:8], plain[:8]))
            if any((wire[i] ^ plain[i]) != key[i % 8] for i in range(8, len(plain))):
                break
            if len(plain) >= 12:
                observations[ordinal].append((h, word(data, pos)))
                if h in targets:
                    shared_masks[h] = (ordinal, data[pos:pos + 6], key, path.name, pos)
            pos = stop
            ordinal += 1
    transforms = {}
    for i, pairs in observations.items():
        if len(pairs) >= 20:
            transform = fit_hash_transform(pairs)
            if transform is not None:
                transforms[i] = transform
    if 0 not in transforms:
        raise ValueError("Too few matching Traditional shards to verify hash transforms.")
    return transforms, shared_masks


def plaintext(wire, key):
    try:
        text = bytes(value ^ key[i % 8] for i, value in enumerate(wire)).decode("utf-8")
    except UnicodeDecodeError:
        return None
    if any(ord(c) < 32 and c not in "\r\n\t" for c in text):
        return None
    return text


def markup_matches(wire, traditional):
    # An 11+ byte literal validates at least three bytes beyond the inferred
    # eight-byte mask. Offset and Chinese bytes are read from the CHS record.
    runs = [run for run in re.findall(rb"[ -~]{11,}", traditional.encode())
            if b"{param" in run or b"<color=" in run or b"</color>" in run]
    placeholders = re.compile(r"\{param\d+(?::[^}]+)?\}")
    for literal in sorted(set(runs), key=len, reverse=True)[:3]:
        for offset in range(len(wire) - len(literal) + 1):
            window = wire[offset:offset + len(literal)]
            mask = bytes(a ^ b for a, b in zip(window, literal))
            if mask[8:] != mask[:-8]:
                continue
            key = bytes(mask[(i - offset) % 8] for i in range(8))
            text = plaintext(wire, key)
            if text and any("\u4e00" <= c <= "\u9fff" for c in text):
                if placeholders.findall(text) == placeholders.findall(traditional) and text.count("|") == traditional.count("|"):
                    yield text, literal.decode()


def recover(h, shard, reference, transforms, shared):
    path, data, _, unique, end = shard
    traditional = reference[h]
    size = len(traditional.encode())
    matches = {}
    for i, (add, xor) in transforms.items():
        if i + 1 >= unique or i + 1 not in transforms:
            continue
        encoded = (((h + add) & UINT32) ^ xor).to_bytes(4, "little")
        pos = data.find(encoded, 4, end)
        if pos < 0 or data.find(encoded, pos + 1, end) >= 0:
            continue
        next_add, next_xor = transforms[i + 1]
        for length in range(max(12, size - 48), min(size + 48, end - pos - 12) + 1):
            stop = pos + 6 + length
            following = ((word(data, stop) ^ next_xor) - next_add) & UINT32
            if following % 512 != h % 512 or following not in reference:
                continue
            wire = data[pos + 6:stop]
            for text, literal in markup_matches(wire, traditional):
                matches[text, pos] = dict(shard=path.name, offset=pos, ordinal=i, byteLength=length,
                                          nextHash=following, ascii=literal)
            if shared and shared[0] == i and shared[1] == data[pos:pos + 6] and length == size:
                text = plaintext(wire, shared[2])
                if text:
                    matches[text, pos] = dict(shard=path.name, offset=pos, ordinal=i, byteLength=length,
                                              nextHash=following, traditionalShard=shared[3], traditionalOffset=shared[4])
    if len(matches) == 1:
        (text, _), evidence = next(iter(matches.items()))
        return text, evidence
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--chs", required=True, help="raw Simplified volume directory or quoted glob")
    parser.add_argument("--cht", required=True, help="raw Traditional volume directory or quoted glob")
    parser.add_argument("--reference", required=True, type=Path, help="same-volume ordered Traditional TextMap JSON")
    parser.add_argument("--hash", type=int, nargs="+", default=[], help="decimal text hashes to recover")
    parser.add_argument("--hash-file", type=Path, help="JSON array of additional decimal hashes")
    parser.add_argument("--output", required=True, type=Path, help="destination TextMap JSON")
    parser.add_argument("--evidence", type=Path, help="optional source offsets and validation details")
    args = parser.parse_args()
    targets = set(args.hash)
    if args.hash_file:
        values = json.loads(args.hash_file.read_text("utf-8-sig"))
        if not isinstance(values, list):
            parser.error("--hash-file must contain a JSON array")
        targets.update(int(h) for h in values)
    if not targets or any(not 0 <= h <= UINT32 for h in targets):
        parser.error("Supply unsigned 32-bit hashes via --hash or --hash-file")
    reference = {int(h): v for h, v in json.loads(args.reference.read_text("utf-8-sig")).items()}
    simplified = load_shards(args.chs)
    transforms, masks = calibrate(load_shards(args.cht), reference, targets)
    output, evidence = {}, {}
    for h in sorted(targets):
        if h not in reference or h % 512 not in simplified:
            continue
        result = recover(h, simplified[h % 512], reference, transforms, masks.get(h))
        if result:
            output[h], evidence[h] = result
    args.output.write_text(json.dumps(output, ensure_ascii=False, indent=2), "utf-8")
    if args.evidence:
        args.evidence.write_text(json.dumps(evidence, ensure_ascii=False, indent=2), "utf-8")
    print(f"Recovered {len(output)} of {len(targets)} requested hashes from Simplified client bytes.")


if __name__ == "__main__":
    main()
