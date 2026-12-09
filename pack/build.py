"""Qualify the dictionary on a reference build and prepare an independent test fixture."""
import argparse
from collections import Counter
from hashlib import md5, sha256
import json
from pathlib import Path
import re
from struct import Struct
from zlib import crc32

HEADER = Struct("<7I")
ENTRY = Struct("<IHHIIH")
BLOCK = Struct("<HHII16s")
EMPTY_SIGNATURE = bytes.fromhex("3412aa5501000000000000000000000000000000")
SET = "dark_carnival_game_mode"
ENGLISH_SHA256 = "38813c14f5b5439293b41c7f250716898a14489c3640d13bdbcc02bef1f44228"
PAIR = re.compile(r'^[ \t]*"([^"\r\n]+)"[ \t]+"((?:[^"\\]|\\.)*)"', re.M)
PARAM = re.compile(r'%[a-zA-Z_][\w.:]*%|\{[a-z]:[^{}]+\}|%[sd]\d+|<[^>]+>|%%')


def need(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return md5(data, usedforsecurity=False).digest()


def unpack(data):
    magic, version, size, inline, length, sums, signature = HEADER.unpack_from(data)
    need((magic, version, inline, sums, signature) == (0x55AA1234, 2, 0, 48, 20),
         "Unsupported directory format")
    end = HEADER.size + size + length
    need(length % BLOCK.size == 0 and data[end+48:] == EMPTY_SIGNATURE,
         "Refusing a signed or unfamiliar archive")
    tree, table = data[HEADER.size:HEADER.size+size], data[HEADER.size+size:end]
    need(data[end:end+48] == digest(tree) + digest(table) + digest(data[:end+32]),
         "Invalid directory checksums")
    return tree, table


def locations(tree):
    pos = 0
    result = {}
    highest = -1

    def word():
        nonlocal pos
        end = tree.index(0, pos)
        value = tree[pos:end]
        pos = end + 1
        return value

    while ext := word():
        while folder := word():
            while name := word():
                _, preload, archive, _, _, stop = ENTRY.unpack_from(tree, pos)
                need(stop == 65535, "Invalid VPK entry")
                if archive != 32767:
                    highest = max(highest, archive)
                if ext == b'txt' and folder == b'resource/localization':
                    key = name.decode()
                    need(key not in result, "Ambiguous localization path")
                    result[key] = pos
                pos += ENTRY.size + preload
    need(pos == len(tree), "Unexpected trailing tree data")
    return result, highest


def read_blob(game, tree, pos):
    checksum, preload, archive, offset, size, _ = ENTRY.unpack_from(tree, pos)
    need(not preload and archive < 32767, "Unsupported localization storage")
    with (game / f"pak01_{archive:03}.vpk").open("rb") as stream:
        stream.seek(offset)
        data = stream.read(size)
    need(len(data) == size and crc32(data) == checksum, "Damaged localization")
    return data


def read_text(game, tree, pos):
    return read_blob(game, tree, pos).decode("utf-8-sig")


def tokens(text):
    pairs = PAIR.findall(text)
    need(len(pairs) == len({key.casefold() for key, _ in pairs}), "Duplicate token")
    return dict(pairs)


def normalize(value):
    value = re.sub(r'(%[A-Za-z_][A-Za-z0-9_]*%)s\b', r'\1 сек.', value).replace("сек..", "сек.")
    value = value.replace("\r\n", "\n").replace("\n", r"\n")
    return re.sub(r'(?<!\\)"', r'\"', value)


def formatting(text):
    # Named values may move for Russian word order. Keep tag nesting and
    # positional specifiers in order, and preserve literal values and breaks.
    return (Counter(PARAM.findall(text)),
            re.findall(r'<[^>]+>|%[sd]\d+', text),
            Counter(re.findall(r'\{[^{}]*\}|\$\w+', text)),
            Counter(re.findall(r'(?<!\w)\d+(?:\.\d+)?(?!\w)', text.replace(',', '.'))),
            text.count('%'), text.count(r'\n'))


def checked_format(text):
    # Russian dates and multipliers use different suffixes.
    return formatting(normalize(text.replace("10th, 2026","10, 2026").replace("2x damage","2 damage")))


def translate(original, english, candidates):
    ru = tokens(original)
    en = tokens(english)
    counts = Counter()
    changes = {}
    existing = {k.casefold() for k in ru}
    for key, value in candidates.items():
        if key not in en:
            counts["absent"] += 1
        elif ru.get(key) and ru[key] != en[key]:
            counts["official"] += 1
        else:
            need(key in ru or key.casefold() not in existing, "Different case: " + key)
            value = normalize(value)
            need(value and not re.search(r'[\x00\r\n]', value), "Invalid value: " + key)
            if checked_format(en[key]) != formatting(value):
                counts["format_skipped"] += 1
                print("Skipped incompatible format:", key)
            elif value == en[key] and key in ru:
                counts["unchanged"] += 1
            else:
                changes[key] = value
    need(not counts["absent"] and not counts["format_skipped"], "Review dictionary against this client")
    counts["applied"] = len(changes)
    counts["official_file_keys"] = len(ru) - 1  # exclude Language
    counts["english_file_keys"] = len(en) - 1
    counts["missing_after_merge"] = len(en.keys() - ru.keys() - changes.keys())
    if not changes:
        return None, counts

    def replace(match):
        key = match[1]
        return match[0][:match.start(2)-match.start()] + changes.get(key, match[2]) + '"'

    text = PAIR.sub(replace, original)
    closing = re.search(r'(?m)^[ \t]*\}\s*\}\s*\Z', text)
    need(closing, "Missing Tokens closing braces")
    additions = ''.join(f'\t\t"{k}"\t"{v}"\r\n' for k, v in changes.items() if k not in ru)
    text = text[:closing.start()] + additions + text[closing.start():]
    need(tokens(text) == ru | changes, "Translation failed round trip")
    return text.encode("utf-8-sig"), counts


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def update_fixture(folder, english, translated, fully_localized, unchanged=False):
    """Small simulated Steam update. The former Uni archive number now belongs to Valve."""
    folder.mkdir(exist_ok=True)
    keys = list(translated)[:3]
    en = {k: english[k] for k in keys}
    en[keys[1]] += " (updated)"
    en["new_event_text"] = "New event text"
    ru = {keys[2]: "Официальный перевод", "other": "Сохранить"}
    if fully_localized:
        ru[keys[0]] = "Переведено в игре"
    if unchanged:
        en = {k: english[k] for k in translated}
        ru = {"other": "Сохранить"}
    tree = bytearray(b"txt\0resource/localization\0")
    content = bytearray(b"new offsets\n")
    for lang, values in (("english", en), ("russian", ru)):
        pairs = ''.join(f'"{k}" "{v}"\n' for k, v in values.items())
        blob = ('"lang"\n{\n"Language" "'+lang+'"\n"Tokens"\n{\n'+pairs+'}\n}\n').encode()
        tree.extend((SET+"_"+lang).encode()+b"\0")
        tree.extend(ENTRY.pack(crc32(blob),0,711,len(content),len(blob),65535))
        content.extend(blob)
    tree.extend(b"\0\0\0")
    table = BLOCK.pack(711,0,0,len(content),digest(content))
    body = HEADER.pack(0x55AA1234,2,len(tree),0,len(table),48,20)+tree+table+digest(tree)+digest(table)
    (folder/"pak01_dir.vpk").write_bytes(body+digest(body)+EMPTY_SIGNATURE)
    (folder/"pak01_711.vpk").write_bytes(content)
    (folder/"pak01_712.vpk").write_bytes(b"unrelated")
    (folder/"steam.inf").write_text("ClientVersion=99999\n", encoding="ascii")


def build(game, locale, out):
    game, out = game.resolve(), out.resolve()
    need(not out.is_relative_to(game), "Output must be outside the game")
    version = re.search(r'^ClientVersion=(\d+)', (game / "steam.inf").read_text(), re.M)[1]
    original = (game / "pak01_dir.vpk").read_bytes()
    tree, table = unpack(original)
    paths, highest = locations(tree)
    index = max(highest, max(row[0] for row in BLOCK.iter_unpack(table))) + 1
    shard = f"pak01_{index:03}.vpk"
    need(index < 32767 and not (game / shard).exists(), "New archive number unavailable")
    pos = paths[SET + "_russian"]
    _, _, source_archive, source_offset, _, _ = ENTRY.unpack_from(tree, pos)
    base = read_blob(game, tree, pos)
    en_pos = paths[SET + "_english"]
    english_blob = read_blob(game, tree, en_pos)
    english = english_blob.decode("utf-8-sig")
    need(sha256(english.encode()).hexdigest() == ENGLISH_SHA256,
         "English source changed. Review translations before updating the reference hash.")
    dictionary = load(locale / "uni-ru.json")
    main = {k:v for k,v in dictionary.items() if not k.startswith("addon/")}
    folder = game.parent / "dota_addons/dark_carnival/resource"
    addon = {lang:(folder / f"addon_{lang}.txt").read_bytes() for lang in ("english","russian")}
    payload, counts = translate(base.decode("utf-8-sig"), english, main)
    need(payload, "No translations to install")
    stats = {"client": version, "shard": shard, "sets": {SET: counts},
             "source_archive": f"pak01_{source_archive:03}.vpk", "source_offset": source_offset}
    updated = bytearray(tree)
    ENTRY.pack_into(updated, pos, crc32(payload), 0, index, 0, len(payload), 65535)

    # VPK v2 uses a per-block algorithm field. Type 0 (MD5) is already used
    # alongside type 1 in this build and is available in the Python standard library.
    blocks = bytearray(table)
    for offset in range(0, len(payload), 1 << 20):
        chunk = payload[offset:offset+(1 << 20)]
        blocks.extend(BLOCK.pack(index, 0, offset, len(chunk), digest(chunk)))
    header = HEADER.pack(0x55AA1234, 2, len(updated), 0, len(blocks), 48, 20)
    body = header + updated + blocks + digest(updated) + digest(blocks)
    patched = body + digest(body) + EMPTY_SIGNATURE

    # Re-open the finished directory, resolve every changed record and verify
    # that replacing those records with the old bytes reproduces the entire tree.
    check_tree, check_table = unpack(patched)
    records, last = locations(check_tree)
    need(last == index and records == paths and check_table.startswith(table), "Unexpected directory changes")
    restored = bytearray(check_tree)
    crc, preload, archive, offset, length, _ = ENTRY.unpack_from(check_tree, pos)
    need((archive, preload, crc, offset, length) == (index, 0, crc32(payload), 0, len(payload)),
         "Bad translated record")
    restored[pos:pos+ENTRY.size] = tree[pos:pos+ENTRY.size]
    need(restored == tree, "Unrelated entries changed")
    covered = 0
    for archive, kind, offset, size, checksum in BLOCK.iter_unpack(check_table[len(table):]):
        need((archive, kind, offset) == (index, 0, covered) and
             digest(payload[offset:offset+size]) == checksum, "Bad block")
        covered += size
    need(covered == len(payload), "Incomplete archive coverage")
    outputs = {"original.vpk": original, "patched.vpk": patched, shard: payload, "base.txt": base}
    stats["sha256"] = {name: sha256(data).hexdigest() for name, data in outputs.items()}
    out.mkdir(parents=True, exist_ok=True)
    # Ship only Uni wording and a fingerprint of each verified English value.
    en = tokens(english)
    other = tokens(addon["english"].decode("utf-8-sig"))
    sources = en | {"addon/"+k:v for k,v in other.items()}
    for key,value in dictionary.items():
        source = sources[key]
        need(checked_format(source) == formatting(normalize(value)), "Format mismatch: "+key)
    # Verify both tables independently, including keys reused with different meanings.
    for prefix,table_bytes in [("",base),("addon/",addon["russian"])]:
        existing = {k.lower():v for k,v in tokens(table_bytes.decode("utf-8-sig")).items()}
        for key,value in sources.items():
            if key.startswith("addon/") != bool(prefix) or not value.strip() or key == prefix+"Language":
                continue
            current = existing.get(key.removeprefix(prefix).lower(),"")
            if key in dictionary:
                need(not re.search("[а-яё]",current,re.I),"Would replace Russian text: "+key)
                current = dictionary[key]
            need(current.strip(),"Missing translation: "+key)
            visible = re.sub(r"<[^>]*>|\{[^{}]+\}|\$\w+","",current)
            need(not re.search("[a-z]",visible,re.I) or re.search("[а-яё]",current,re.I),"English only: "+key)
    for lang,data in addon.items():
        (out / f"addon_{lang}.txt").write_bytes(data)
    catalog = [[key, sha256(sources[key].encode()).hexdigest(), normalize(value)]
               for key, value in dictionary.items()]
    (out / "catalog.json").write_text(json.dumps(catalog, ensure_ascii=False), encoding="utf-8")
    # Sparse copies contain only the two localization ranges needed by the tests.
    fixture = out / "reference"
    fixture.mkdir(exist_ok=True)
    (fixture / "steam.inf").write_text("ClientVersion=" + version + "\n", encoding="ascii")
    for record, blob in ((pos, base), (en_pos, english_blob)):
        _, _, archive, offset, _, _ = ENTRY.unpack_from(tree, record)
        target = fixture / f"pak01_{archive:03}.vpk"
        with target.open("r+b" if target.exists() else "wb") as f:
            f.seek(offset)
            f.write(blob)
    (fixture / "pak01_dir.vpk").write_bytes(original)
    update_fixture(out / "update", en, main, False)
    update_fixture(out / "localized", en, main, True)
    update_fixture(out / "unchanged", en, main, False, unchanged=True)
    for name, data in outputs.items():
        (out / name).write_bytes(data)
    report = json.dumps(stats, ensure_ascii=False, indent=2)
    (out / "stats.json").write_text(report + "\n", encoding="utf-8")
    print(report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("game", "locale", "out"):
        parser.add_argument(arg, type=Path)
    build(**vars(parser.parse_args()))
