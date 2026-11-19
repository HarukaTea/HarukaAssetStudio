"""从国服测试 7.2.52.49468064 客户端提取 Anastasya 的技能文本。

Python 3.10+，仅使用标准库。单独复制本文件即可，不需要相邻 JSON 或 reference。
运行示例（把路径换成实际位置）
    python extract_anastasya_7_2_52.py "D:/游戏测试服" --cli "D:/HarukaGIStudio/HarukaStudio.CLI.exe" --output "./输出"

输入需要完整客户端及 HarukaStudio CLI 发行目录，EXE 旁边的 bin 必须保留。
脚本调用 CLI 读取 BLB3，Python 负责解释 rawdata 字段。运行时不访问网络。
没有实现任意构建、任意角色的通用解码器；倍率、命座不在本例范围。

数字的来源
    10000149  来自角色表 id 字段，侧栏图标解码为 UI_AvatarIcon_Side_Anastasya。
    14901     来自同一角色记录的 skillDepotId，指向技能组表的一条记录。
    11491 等  来自该技能组的 skills / energySkill，再指向技能表的记录。
    14921 等  来自技能组的固有天赋引用，再指向 ProudSkill 表的天赋组。
    文本哈希   来自技能/天赋记录的 nameTextMapHash、descTextMapHash。
    0x5F54 等 是原始负载内从零开始的字节偏移，不是整个 .blk 的偏移或角色 ID。
    XOR/减法常数是本版字段混淆规则，不能从表名的路径哈希推导。

规则验证的参照
    Dimbreath 7.2.0 快照提供表名、字段含义和两版共有角色的已知值。
    https://gitlab.com/Dimbreath/AnimeGameData2/-/tree/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/ExcelBinOutput
    本例 14 项文字用 Nanoka 同版原文校准正文常数，并核对本机记录边界。
    https://static.nanoka.cc/gi/7.2.52/zh/character/10000149.json
    文件内保存的是偏移、哈希和解码参数，没有保存技能正文。
"""

import argparse
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import tempfile


# test3_gitest.map 已确认这四张表在 00/25539185.blk。
# 完整负载 SHA-256 锁定实测构建；即使客户端版本号相同，文件变化也会拒绝。
# 这些哈希是 rawdata 的校验值，与对象属性面板的对象哈希范围可能不同。
TABLE_DIGESTS = {
    "Avatar": "0e3371fa4433438c88ddf5f6cb3cb6b4b76f7e223aa3d247d2597e6b49da3427",
    "AvatarSkillDepot": "a6c53c64aa4ddf7517e7c9018656acc4281788172461115c977910be79b3b639",
    "AvatarSkill": "706f06359ffa9f62f3cb643d26e527a352d73c34d5bae376155ea7e3c17424ec",
    "ProudSkill": "2fa97c1892071b8e6f3514f78ca3782050c0a2f1bb443c33817e009ae6588bf5",
}

# 同布局旧记录交叉验证得到的字段位置，每项为 ID、名称哈希、描述哈希。
# 读取位置后再核对技能组引用，下面没有把 11491/11492/11495 当作输出写死。
ACTIVE_OFFSETS = [
    (0x11ECE, 0x11ED2, 0x11EA7),
    (0x11F34, 0x11F38, 0x11F27),
    (0x120AE, 0x120B2, 0x1209D),
]
PASSIVE_OFFSETS = [
    (0x227D0C, 0x227CDA, 0x227C7A),
    (0x227E72, 0x227E40, 0x227DE0),
    (0x227FD0, 0x227FA2, 0x227F42),
    (0x22812E, 0x228100, 0x2280A0),
]

# 本机 CHS Medium 的 14 条已定位记录。
# 键为文本哈希；值为（正文偏移，UTF-8 字节数，八字节加法常数，分片 SHA-256）。
# 常数通过同版公开文本校准。边界另用目标哈希和已知后继记录验证。
# 此处只是保存已验证记录，尚不能发现或独立解码任意未知文本。
TEXT_RECORDS = {
    # 普通攻击，名称；技能/天赋 ID 11491。
    1568818573: (0x5208, 12, 0xb0ed57ae794b7c68,
                 "985df1487c3687070bcc640495125fa4aa352e82cade6801ba95365eb0e12358"),
    # 普通攻击，说明；技能/天赋 ID 11491。
    3138815160: (0x6A32, 495, 0xf9db39994e5ad35a,
                 "371adc0500a387a3ea15583f1a9f3ba3d96564993e97a0aaccb8d544efc49b09"),
    # 元素战技，名称；技能/天赋 ID 11492。
    2332780669: (0x406A, 12, 0x64cdfd987105273a,
                 "89041d69c32f810e8bfe2d75810afe11fceddcc9ff4538ecfac1f0b1b44a8626"),
    # 元素战技，说明；技能/天赋 ID 11492。
    337269760: (0x4383, 1482, 0xceb8d446db921b40,
                 "74532941b1c2c976d360107316ddb945c7764d538a92ad1d265e3ea439177168"),
    # 元素爆发，名称；技能/天赋 ID 11495。
    3028340901: (0x542F, 12, 0x4966e412ab7c16fa,
                 "06d09bded66252a3d2c8d73cddfcb0685c85fbb9182679c44cbd78b7d4b79d51"),
    # 元素爆发，说明；技能/天赋 ID 11495。
    4004894784: (0x1052, 1606, 0x54fc095b9fab4094,
                 "d1123169d0c207853b19b3e8aadafca0b045062d62441e97a517763ee18eeb18"),
    # 固有天赋（突破 1），名称；技能/天赋 ID 1492101。
    3377220909: (0x44E8, 15, 0xabf4632b7212eb34,
                 "25077db6c2ecc10281129901fab0078c1957d342e8f84b16adf86902d4bb456e"),
    # 固有天赋（突破 1），说明；技能/天赋 ID 1492101。
    1363336371: (0x14D, 405, 0x9fc4b15393840c80,
                 "75c38e42bc04501dfaadca9e68fa022f792a9dd71f1a6e392a867d76899330f8"),
    # 固有天赋（突破 4），名称；技能/天赋 ID 1492201。
    1772859845: (0x3C28, 15, 0xd8199de69c103df0,
                 "a8ad71ba378353e2cd69495312985973b428807b18d5fc90018480d3a9f0c75c"),
    # 固有天赋（突破 4），说明；技能/天赋 ID 1492201。
    2932299939: (0xFFC, 503, 0x186d54b9777bc6f8,
                 "c16ecfed9f7aed3e050592b0edabf841dc00a144b57c6006a1e0ad7fbc86d68a"),
    # 固有天赋，名称；技能/天赋 ID 1492301。
    1737641421: (0x6BDC, 26, 0x7fbb7cbbae99be0a,
                 "c4fe8bcc4c57d5a83a5dcef8c14638f7dfb51333b65bba9ba65012999ffb8f49"),
    # 固有天赋，说明；技能/天赋 ID 1492301。
    3047748675: (0x175F, 546, 0x2e65b6b3468d3114,
                 "749c4563296f0cd46d0efc4ebf116adaecbb7af7d8928246fd367b4f3483157c"),
    # 固有天赋，名称；技能/天赋 ID 1492501。
    3054546053: (0x6301, 15, 0x66f6b68c61e4a030,
                 "19b5c5069669234e9c768b954a13ba2b79de2303d11d2f2964b1eac2e27f1b02"),
    # 固有天赋，说明；技能/天赋 ID 1492501。
    3531570339: (0x12BE, 308, 0x50d4b4402a4ba16c,
                 "c16ecfed9f7aed3e050592b0edabf841dc00a144b57c6006a1e0ad7fbc86d68a"),
}


def index_name(logical_path):
    # 客户端索引短名：ASCII 路径补零到 256 字节 → MD5 → 摘要[1:5] 小端。
    # 角色表的结果 9930d6e8 是文件索引短名，与角色 ID 10000149 无关。
    raw = logical_path.encode("ascii")
    if len(raw) > 256:
        raise ValueError("逻辑路径超过本例验证范围")
    digest = hashlib.md5(raw.ljust(256, b"\0")).digest()
    return f"{int.from_bytes(digest[1:5], 'little'):08x}"


def u32(data, offset):
    # '<I' 表示小端、无符号、四字节整数。
    return struct.unpack_from("<I", data, offset)[0]


def verify(data, expected, subject):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"{subject} 与已验证的 7.2.52 原始负载不符，请核对构建及 XOR 设置。")


def export_payloads(cli, archive, destination, names):
    if not archive.is_file():
        raise ValueError(f"未找到客户端资源包 {archive}")
    # --key 0x00 保留原始负载；之后仍要按各字段自己的规则解码。
    subprocess.run(
        [str(cli.resolve()), str(archive.resolve()), str(destination),
         "--types", "MiHoYoBinData", "--names", "^(" + "|".join(sorted(names)) + ")$",
         "--key", "0x00", "--silent"],
        check=True,
    )
    files = {p.stem.lower(): p for p in destination.rglob("*") if p.is_file()}
    missing = set(names) - files.keys()
    if missing:
        raise ValueError("未导出所需原始负载 " + ", ".join(sorted(missing)))
    return {name: files[name].read_bytes() for name in names}


def read_avatar(data):
    # 先前沿映射搜索 Anastasya，再在角色表对照图标定位到这条记录。
    # 本例记录起于 0xCA43，长 415 字节；偏移已经过完整负载哈希检查。
    # 侧栏图标正文在 0xCAE4，长度字段在它前面两字节。
    icon_offset = 0xCAE4
    size = struct.unpack_from("<H", data, icon_offset - 2)[0] - 18225
    key = bytes.fromhex("CF B8 CF A0 5F 1D B2 D5")
    icon = bytes(b ^ key[i % 8] for i, b in enumerate(
        data[icon_offset:icon_offset + size])).decode("ascii")
    if icon != "UI_AvatarIcon_Side_Anastasya":
        raise ValueError("角色记录的侧栏图标与 Anastasya 不符")

    # 0xCA4D 的 B0 00 32 55 → 0x553200B0 XOR 0x55AA97A5 → 10000149。
    # 0xCB1C 的 9B 40 B3 6F → 0x6FB3409B XOR 0x6FB37AAE → 14901。
    # 14901 由文件读出，不能把角色 ID 的末尾几位当作通用计算公式。
    return {
        "id": u32(data, 0xCA4D) ^ 0x55AA97A5,
        "sideIconName": icon,
        "skillDepotId": u32(data, 0xCB1C) ^ 0x6FB37AAE,
        "fieldOffsets": {"id": "0xCA4D", "sideIconName": "0xCAE4", "skillDepotId": "0xCB1C"},
    }


def read_depot(data, depot_id):
    # 将角色表提供的 14901 编码成组 ID 字段的表示，再定位字节。
    # 14901 XOR 0x0A40A46C = 0x0A409E59，即小端 59 9E 40 0A。
    needle = (depot_id ^ 0x0A40A46C).to_bytes(4, "little")
    if data.count(needle) != 1:
        raise ValueError("技能组 ID 未唯一定位")
    id_offset = data.index(needle)  # 本例为 0x5FB2。
    marker = data.rfind(bytes.fromhex("1F 33 4C 5E"), max(0, id_offset - 256), id_offset)
    if marker < 0:
        raise ValueError("缺少技能槽定位标记")

    # 本例 marker=0x5F50，后面四个槽从 0x5F54 起，各四字节。
    # 第一个槽 15 54 03 12 → 0x12035415 XOR 0x120378F6 → 11491。
    # 171 个共有旧技能组的四个槽验证了此规则。
    skills = [u32(data, marker + 4 + i * 4) ^ 0x120378F6 for i in range(4)]
    # 爆发字段在 marker 前 14 字节，用减法。159 个旧组验证了此相对位置。
    # 本例 0x5F42 的 51 1D 19 00 → 0x00191D51 - 0x18F06A → 11495。
    energy = (u32(data, marker - 14) - 0x18F06A) & 0xFFFFFFFF

    passive_marker = data.rfind(bytes.fromhex("E9 33 8B 16"), max(0, id_offset - 100), id_offset)
    if passive_marker < 0:
        raise ValueError("缺少固有天赋定位标记")
    pos = passive_marker + 4
    opens = []
    # 五个槽中本例有四个非空；0x9F41 是空槽标记。
    for _ in range(5):
        start = pos
        tag = struct.unpack_from("<H", data, pos)[0]
        pos += 2
        if tag == 0x9F41:
            continue
        if tag not in (0x9F3A, 0x9F42):
            raise ValueError("未知固有天赋槽标记")
        # 首项 9C 28 71 07，经此运算得到天赋组 14921。
        group = ((u32(data, pos) + 0x842) & 0xFFFFFFFF) ^ 0x07710A97
        pos += 4
        promote = 0
        if tag == 0x9F3A:  # 这个标记表示后面还有突破等级字段。
            encoded = u32(data, pos)
            if encoded not in (0x4026D330, 0x4026D335):
                raise ValueError("未知突破等级编码")
            promote = {0x4026D330: 1, 0x4026D335: 4}[encoded]
            pos += 4
        opens.append({"proudSkillGroupId": group, "needAvatarPromoteLevel": promote,
                      "slotOffset": hex(start)})
    if pos != id_offset:
        raise ValueError("技能组记录的尾部边界不匹配")
    return {"id": depot_id, "idOffset": hex(id_offset), "skills": skills, "energySkill": energy,
            "skillsOffset": hex(marker + 4), "energySkillOffset": hex(marker - 14),
            "inherentProudSkillOpens": opens}


def read_skills(active_data, passive_data, depot):
    rows = []
    references = [x for x in depot["skills"] if x] + [depot["energySkill"]]
    slots = ["普通攻击", "元素战技", "元素爆发"]
    if len(references) != len(ACTIVE_OFFSETS):
        raise ValueError("主动技能引用数量不匹配")
    for reference, slot, offsets in zip(references, slots, ACTIVE_OFFSETS):
        id_pos, name_pos, desc_pos = offsets
        skill_id = u32(active_data, id_pos) ^ 0x2F6D531E
        if skill_id != reference:
            raise ValueError("技能组引用与技能表 ID 不一致")
        # 例如战技 11492：名称字段原始整数 0x5F2DD69D，解得 2332780669。
        # 描述字段原始整数 0xE5E2EEDF，解得 337269760；& 保留最低 32 位。
        rows.append({
            "id": skill_id, "slot": slot,
            "nameTextMapHash": (u32(active_data, name_pos) - 0xD4226E20) & 0xFFFFFFFF,
            "descTextMapHash": ((u32(active_data, desc_pos) ^ 0x095A06AB) - 0xD89E9474) & 0xFFFFFFFF,
            "fieldOffsets": dict(zip(("id", "nameTextMapHash", "descTextMapHash"), map(hex, offsets))),
        })

    opens = depot["inherentProudSkillOpens"]
    if len(opens) != len(PASSIVE_OFFSETS):
        raise ValueError("固有天赋引用数量不匹配")
    for reference, offsets in zip(opens, PASSIVE_OFFSETS):
        id_pos, name_pos, desc_pos = offsets
        # ProudSkill 的组字段紧接在此布局的描述哈希后面。
        group = u32(passive_data, desc_pos + 4) ^ 0xDBF51E68
        if group != reference["proudSkillGroupId"]:
            raise ValueError("固有天赋组引用与 ProudSkill 表不一致")
        level = reference["needAvatarPromoteLevel"]
        # 首条记录 ID 解得 1492101；实际读取此字段，未用拼接数字代替读取。
        rows.append({
            "id": (u32(passive_data, id_pos) - 0x5672BC4F) & 0xFFFFFFFF,
            "slot": f"固有天赋（突破 {level}）" if level else "固有天赋",
            "proudSkillGroupId": group, "needAvatarPromoteLevel": level,
            "nameTextMapHash": (u32(passive_data, name_pos) - 0x720EAC55) & 0xFFFFFFFF,
            "descTextMapHash": (u32(passive_data, desc_pos) - 0x47C9E39B) & 0xFFFFFFFF,
            "fieldOffsets": dict(zip(("id", "nameTextMapHash", "descTextMapHash"), map(hex, offsets))),
        })
    return rows


def text_index(text_hash):
    # 337269760 % 512 = 0，表示 Medium 简中第 0 分片。
    # 这只能定位文件，正文记录还要使用已核验的偏移和长度。
    return index_name(f"Data/_ExcelBinOutput/TextMap_Medium/CHS/Hash/{text_hash % 512}.MiHoYoBinData")


def decode_text(data, text_hash):
    offset, size, addend, digest = TEXT_RECORDS[text_hash]
    verify(data, digest, f"CHS/{text_hash % 512}")
    encoded = data[offset:offset + size]
    if len(encoded) != size:
        raise ValueError("文本记录超出分片范围")
    plain = bytearray()
    # 本版正文每八字节小端整数减去该记录的常数；末组按剩余字节宽度取模。
    # 此步骤与导出选项的逐字节 XOR 是两种不同的运算。
    for pos in range(0, size, 8):
        word = encoded[pos:pos + 8]
        value = (int.from_bytes(word, "little") - addend) % (1 << (8 * len(word)))
        plain.extend(value.to_bytes(len(word), "little"))
    return plain.decode("utf-8")


def main():
    parser = argparse.ArgumentParser(description="从本机国服测试 7.2.52 提取 Anastasya 的技能字段与中文说明")
    parser.add_argument("client", type=Path, help="包含 YuanShen_Data 的客户端根目录")
    parser.add_argument("--cli", required=True, type=Path, help="HarukaStudio.CLI.exe 的路径")
    parser.add_argument("--output", type=Path, default=Path("Anastasya_输出"), help="输出目录")
    args = parser.parse_args()
    try:
        if not args.cli.is_file():
            raise ValueError("未找到 CLI，请保留完整发行目录并指定其中的 HarukaStudio.CLI.exe")
        blocks = args.client / "YuanShen_Data/StreamingAssets/AssetBundles/blocks"
        with tempfile.TemporaryDirectory(prefix="haruka-anastasya-") as temp:
            temp = Path(temp)
            names = {kind: index_name(f"Data/_ExcelBinOutput/{kind}ExcelConfigData.MiHoYoBinData")
                     for kind in TABLE_DIGESTS}
            print("Exporting and validating four native tables...")
            raw = export_payloads(args.cli, blocks / "00/25539185.blk", temp / "tables", names.values())
            tables = {kind: raw[name] for kind, name in names.items()}
            for kind, digest in TABLE_DIGESTS.items():
                verify(tables[kind], digest, kind + "ExcelConfigData")
            avatar = read_avatar(tables["Avatar"])
            depot = read_depot(tables["AvatarSkillDepot"], avatar["skillDepotId"])
            rows = read_skills(tables["AvatarSkill"], tables["ProudSkill"], depot)
            print(f"Avatar {avatar['id']} -> depot {depot['id']} -> {len(rows)} skills/talents.")

            hashes = {row[field] for row in rows for field in ("nameTextMapHash", "descTextMapHash")}
            if hashes != TEXT_RECORDS.keys():
                raise ValueError("技能表读出的文本哈希与已验证的文本记录不匹配")
            print("Exporting and decoding 13 CHS Medium shards...")
            shards = export_payloads(args.cli, blocks / "01/36619619.blk",
                                     temp / "texts", {text_index(h) for h in hashes})
            texts = {str(h): decode_text(shards[text_index(h)], h) for h in sorted(hashes)}
            for row in rows:
                row["name"] = texts[str(row["nameTextMapHash"])]
                row["description"] = texts[str(row["descTextMapHash"])]
                row["textSources"] = {
                    field: {"indexName": text_index(row[field]), "shard": row[field] % 512,
                            "textOffset": hex(TEXT_RECORDS[row[field]][0]),
                            "byteLength": TEXT_RECORDS[row[field]][1]}
                    for field in ("nameTextMapHash", "descTextMapHash")
                }

        # 所有输入验证通过后才写输出；原始客户端文件只读。
        args.output.mkdir(parents=True, exist_ok=True)
        result = {"clientBuild": "7.2.52.49468064", "avatar": avatar, "skillDepot": depot, "skills": rows}
        for name, value in [("Anastasya_解析结果.json", result), ("Anastasya_TextMapCHS.json", texts)]:
            (args.output / name).write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", "utf-8")
        lines = ["Anastasya · 国服测试 7.2.52", f"角色 {avatar['id']} / 技能组 {depot['id']}"]
        for row in rows:
            readable = re.sub(r"<color=#[0-9a-fA-F]{6,8}>|</color>|</?i>", "", row["description"]).replace("\\n", "\n")
            lines.extend(["", f"{row['slot']} · {row['name']}（{row['id']}）", readable])
        (args.output / "Anastasya_技能原文.txt").write_text("\n".join(lines) + "\n", "utf-8-sig")
        print(f"Verified 7 skills/talents and 14 text fields. Output: {args.output.resolve()}")
    except (OSError, ValueError, struct.error, subprocess.CalledProcessError) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()

