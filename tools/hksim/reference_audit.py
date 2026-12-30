"""Inventory embedded Havok motion in SE archives without extracting game files."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import posixpath
import struct

import lz4.frame


def members(stream):
    """Named v105 BSA members. The caller must read payloads after reading the index."""
    magic, version, offset, flags, folders, files, _, names, _ = struct.unpack("<4s8I", stream.read(36))
    if magic != b"BSA\0" or version != 105 or flags & 3 != 3:
        raise ValueError("Expected a named SE BSA")
    stream.seek(offset)
    counts = [struct.unpack("<8xI12x", stream.read(24))[0] for _ in range(folders)]
    entries = []
    for count in counts:
        folder = stream.read(stream.read(1)[0]).rstrip(b"\0").decode("latin1")
        for _ in range(count):
            size, pos = struct.unpack("<8xII", stream.read(16))
            entries.append((folder, pos, size & 0x3fffffff, bool(flags & 4) ^ bool(size & 0x40000000)))
    filenames = stream.read(names).rstrip(b"\0").split(b"\0") if names else []
    if len(entries) != files or len(filenames) != files:
        raise ValueError("Incomplete BSA name table")
    for (folder, pos, size, compressed), name in zip(entries, filenames):
        path = (folder + "/" + name.decode("latin1")).replace("\\", "/").lower()
        yield path, (pos, size, compressed, flags & 0x100)


def payload(stream, pos, size, compressed, prefixed):
    stream.seek(pos)
    data = stream.read(size)
    if len(data) != size:
        raise ValueError("Short BSA member")
    if prefixed:
        data = data[1 + data[0]:]
    if compressed:
        length, = struct.unpack_from("<I", data)
        data = lz4.frame.decompress(data[4:])
        if len(data) != length:
            raise ValueError("Short LZ4 payload")
    return data


def inspect(data):
    # hk_2010.2.0-r1, 64-bit little-endian. Pointer words in packfiles
    # are placeholders: resolve the fixups, not the raw pointer values.
    if (struct.unpack_from("<II4xI2B2xI", data) != (0x57e0e057, 0x10c0c010, 8, 8, 1, 3)
            or not data.startswith(b"hk_2010.2.0-r1\0", 40) or data[62:64] != b"\xff\xff"):
        raise ValueError("Unsupported HKX header")
    names, = struct.unpack_from("<I", data, 84)
    base, local, glob, virt, end, _, size = struct.unpack_from("<7I", data, 180)
    if not (names < base and local <= glob <= virt <= end <= size <= len(data) - base):
        raise ValueError("Invalid section bounds")

    def records(start, stop, width):
        for i in range(base + start, base + stop - width + 1, width):
            row = struct.unpack_from("<II" if width == 8 else "<III", data, i)
            if row[0] != 0xffffffff:
                yield row

    objects = {}
    for src, section, offset in records(virt, end, 12):
        if section != 0 or src >= local or names + offset >= base:
            raise ValueError("Invalid virtual fixup")
        objects[src] = data[names + offset:data.index(0, names + offset, base)].decode("ascii")
    if objects.get(0) != "hkRootLevelContainer":
        raise ValueError("Missing container")
    links = {src: dst for src, dst in records(local, glob, 8)}
    for src, section, dst in records(glob, virt, 12):
        if section != 2:
            raise ValueError("Unexpected global fixup")
        links[src] = dst
    return base, objects, links


def reference_samples(data, base, dst, links):
    duration, n = struct.unpack_from("<f12xI", data, base + dst + 48)
    if not n:
        return duration, []
    start = base + links[dst + 56]
    return duration, [struct.unpack_from("<4f", data, start + 16*i) for i in range(n)]


def audit(archives):
    counts, types, targets = Counter(), Counter(), Counter()
    references, errors, sources, clips, tagfiles = [], [], {}, {}, []
    for archive in archives:
        with archive.open("rb") as stream:
            index = [(name, entry) for name, entry in members(stream) if name.endswith(".hkx")]
            if not index:
                continue
            digest = hashlib.sha256()
            for name, entry in index:
                counts["hkx"] += 1
                try:
                    data = payload(stream, *entry)
                    digest.update(name.encode() + b"\0" + hashlib.sha256(data).digest())
                    if data.startswith(bytes.fromhex("1e0db0cacefa11d0")):
                        # Self-describing tagfiles use a different serialization.
                        tagfiles.append(dict(file=name, mentionsDefaultFrame=b"hkaDefaultAnimatedReferenceFrame" in data))
                        continue
                    base, objects, links = inspect(data)
                    types.update(objects.values())
                    graph = "hkbBehaviorGraph" in objects.values()
                    frame = any(t.endswith("AnimatedReferenceFrame") for t in objects.values())
                    counts["behaviors"] += int(graph)
                    counts["referenceFiles"] += int(frame)
                    counts["behaviorsWithFrame"] += int(graph and frame)
                    def string(src):
                        if src not in links:
                            return ""
                        pos = base + links[src]
                        return data[pos:data.index(0, pos)].decode("latin1")
                    for src, kind in objects.items():
                        if kind == "hkbClipGenerator" and "/behaviors/" in name:
                            # Direct project-relative paths; no wildcard matching by basename.
                            folder = name.split("/behaviors/")[0]
                            path = posixpath.normpath(folder + "/" + string(src + 72).replace("\\", "/").lower())
                            clips.setdefault(path, []).append(dict(graph=name, clip=string(src + 56),
                                flags=data[base + src + 115], mode=data[base + src + 114],
                                crop=struct.unpack_from("<ff", data, base + src + 88)))
                        if not (kind.startswith("hka") and kind.endswith("Animation")):
                            continue
                        counts["animations"] += 1
                        if data[base + src + 32:base + src + 40] != bytes(8):
                            raise ValueError("Unexpected nonzero pointer placeholder")
                        dst = links.get(src + 32)
                        if dst is None:
                            counts["null"] += 1
                            continue
                        target = objects[dst]
                        targets[target] += 1
                        row = dict(archive=archive.name, file=name, animation=kind, target=target)
                        if target == "hkaDefaultAnimatedReferenceFrame":
                            duration, samples = reference_samples(data, base, dst, links)
                            row.update(duration=duration, samples=len(samples), varying=len(set(samples)) > 1,
                                       first=samples[0] if samples else None, last=samples[-1] if samples else None)
                        references.append(row)
                except Exception as exc:
                    errors.append([archive.name, name, str(exc)])
            sources[archive.name] = dict(files=len(index), digest=digest.hexdigest())
    for row in references:
        row["directClips"] = clips.get(row["file"], [])
        counts["directClips"] += len(row["directClips"])
    return dict(archives=len(archives), sources=sources, counts=counts, targets=targets,
                classes={k: v for k, v in sorted(types.items()) if k.endswith(("Animation", "ReferenceFrame"))
                         or k in ("hkaAnimationContainer", "hkbBehaviorGraph", "hkbClipGenerator")},
                references=references, tagfilesNotDecoded=tagfiles, errors=errors)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="An SE BSA or a directory of BSAs")
    source = parser.parse_args().source
    archives = sorted(source.glob("*.[bB][sS][aA]")) if source.is_dir() else [source]
    result = audit(archives)
    print(json.dumps(result, indent=2))
    if result["errors"] or not result["sources"]:
        raise SystemExit(1)
