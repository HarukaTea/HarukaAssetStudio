"""Extract Danica's active skills and passive talents from CN beta 7.2.52 client files."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile


# The profile records offsets, hashes and additive constants without storing the text.
PROFILE = Path(__file__).with_name("danica_7_2_52_chs.json")


def export_shards(client, directory, cli, skills):
    block = client if client.is_file() else client / "YuanShen_Data/StreamingAssets/AssetBundles/blocks/01/36619619.blk"
    if not block.is_file():
        raise ValueError(f"未找到简中 Medium 资源包：{block}")
    if cli is None:
        dist = Path(__file__).resolve().parents[1] / "dist"
        cli = next((exe for exe in (dist / "skill-chain/net11.0-windows/HarukaStudio.CLI.exe",
                                    dist / "net11.0-windows/HarukaStudio.CLI.exe") if exe.is_file()), None)
    if cli is None or not cli.is_file():
        raise ValueError("请通过 --cli 指定已发布的 HarukaStudio.CLI.exe。")
    names = sorted({skill[field]["indexName"] for skill in skills for field in ("name", "description")})
    subprocess.run([str(cli.resolve()), str(block.resolve()), str(directory), "--types", "MiHoYoBinData",
                    "--names", "^(" + "|".join(names) + ")$", "--key", "0x00", "--silent"], check=True)


def read_field(field, files):
    path = files.get(field["indexName"])
    if not path:
        raise ValueError(f"缺少分片 {field['indexName']}。")
    raw = path.read_bytes()
    if hashlib.sha256(raw).hexdigest() != field["sha256"]:
        raise ValueError(f"{path.name} 与已验证的国服 7.2.52 原始分片不符，请核对构建及 XOR 设置。")
    start = field["textOffset"]
    encoded = raw[start:start + field["byteLength"]]
    addend = int(field["wordAddend"], 16)
    plain = bytearray()
    for i in range(0, len(encoded), 8):
        word = encoded[i:i + 8]
        modulus = 1 << (8 * len(word))
        value = (int.from_bytes(word, "little") - addend) % modulus
        plain.extend(value.to_bytes(len(word), "little"))
    return plain.decode("utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path, help="测试服客户端根目录或 36619619.blk")
    parser.add_argument("--cli", type=Path, help="HarukaStudio.CLI.exe 路径")
    parser.add_argument("--output", required=True, type=Path, help="输出目录")
    args = parser.parse_args()
    try:
        skills = json.loads(PROFILE.read_text("utf-8"))
        with tempfile.TemporaryDirectory(prefix="haruka-danica-") as temp:
            raw_dir = Path(temp)
            export_shards(args.client, raw_dir, args.cli, skills)
            files = {p.stem.lower(): p for p in raw_dir.rglob("*") if p.is_file()}
            text_map = {}
            lines = ["达妮卡 · 国服测试 7.2.52", "角色 10000147 / 技能组 14701"]
            for skill in skills:
                name_field, desc_field = skill["name"], skill["description"]
                name = read_field(name_field, files)
                desc = read_field(desc_field, files)
                text_map[str(name_field["textHash"])] = name
                text_map[str(desc_field["textHash"])] = desc
                readable = re.sub(r"<color=#[0-9a-fA-F]{6,8}>|</color>|</?i>", "", desc).replace("\\n", "\n")
                lines.extend(["", f"{skill['slot']} · {name}（{skill['skillId']}）", readable])
        args.output.mkdir(parents=True, exist_ok=True)
        (args.output / "Danica_TextMapCHS.json").write_text(json.dumps(text_map, ensure_ascii=False, indent=2) + "\n", "utf-8")
        (args.output / "Danica_技能原文.txt").write_text("\n".join(lines) + "\n", "utf-8-sig")
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()
