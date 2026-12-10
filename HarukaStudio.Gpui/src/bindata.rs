use super::*;
use base64::Engine;
use regex::Regex;
use std::sync::LazyLock;

pub struct BinData {
    doc: Value,
    revision: usize,
    commands: Sender<Value>,
    input: Entity<Search>,
    records: Vec<String>,
    visible: Vec<usize>,
    bytes: Vec<u8>,
    hex: bool,
    xor: bool,
    skills: Value,
    promotions: Value,
    skill_result: Value,
    promotion_result: Value,
    skill: usize,
    level: usize,
    stage: usize,
    expanded: HashSet<String>,
    choice: Option<Choice>,
    row_scroll: UniformListScrollHandle,
    pub report_scroll: ScrollHandle,
}

fn display(v: &Value) -> String {
    match v {
        Value::String(s) => s.clone(),
        Value::Null => "—".into(),
        _ => v.to_string(),
    }
}
fn readable(s: &str) -> String {
    static TAGS: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)</?(?:b|i)>|<color=#[a-f0-9]{6,8}>|</color>").unwrap());
    TAGS.replace_all(s, "").replace("\\n", "\n")
}
fn attribute(template: &str, values: &Value) -> String {
    static PARAM: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"\{param(\d+):(I|P|F[12]P?)\}").unwrap());
    readable(&PARAM.replace_all(template, |c: &regex::Captures| {
        let Some(n) = c[1]
            .parse::<usize>()
            .ok()
            .and_then(|v| v.checked_sub(1))
            .and_then(|i| values[i].as_f64())
        else {
            return c[0].to_owned();
        };
        let format = &c[2];
        let percent = format.ends_with('P');
        let n = if percent { n * 100. } else { n };
        let value = if format.starts_with("F1") {
            format!("{n:.1}")
        } else if format.starts_with("F2") {
            format!("{n:.2}")
        } else {
            format!("{:.9}", n)
                .trim_end_matches('0')
                .trim_end_matches('.')
                .into()
        };
        if percent { value + "%" } else { value }
    }))
}

#[derive(Copy, Clone, PartialEq, Eq, Debug)]
enum Choice {
    ByteSource,
    Depot,
    Skill,
    Level,
    Stage,
}

impl BinData {
    pub fn new(
        doc: Value,
        revision: usize,
        commands: Sender<Value>,
        cx: &mut Context<Self>,
    ) -> Self {
        let input = cx.new(|cx| {
            Search::labeled(
                if doc["avatars"].is_array() {
                    "中文名、ID、图标或哈希"
                } else {
                    "ID、名称、哈希或数值"
                },
                false,
                cx,
            )
        });
        cx.subscribe(&input, |s, _, q: &search::Edited, cx| {
            s.filter(&q.0);
            cx.notify();
        })
        .detach();
        let bytes = base64::engine::general_purpose::STANDARD
            .decode(string(&doc["hex"]))
            .unwrap_or_default();
        let mut view = Self {
            revision,
            commands,
            input,
            bytes,
            records: vec![],
            visible: vec![],
            hex: doc["recognized"] != true,
            xor: number(&doc["selectedKey"]) != 0,
            skills: Value::Null,
            promotions: Value::Null,
            skill_result: Value::Null,
            promotion_result: Value::Null,
            skill: 0,
            level: 0,
            stage: 0,
            expanded: HashSet::new(),
            choice: None,
            row_scroll: Default::default(),
            report_scroll: Default::default(),
            doc,
        };
        view.index();
        if view.doc["nativeAvatarText"] == true {
            view.send(json!({"type":"previewNativeAvatarText"}));
        }
        view
    }
    fn send(&self, mut message: Value) {
        message["revision"] = json!(self.revision);
        message["view"] = json!("preview");
        let _ = self.commands.send(message);
    }
    fn index(&mut self) {
        self.records = if self.doc["avatars"].is_array() {
            array(&self.doc["avatars"])
                .iter()
                .map(|a| {
                    format!(
                        "{}    {}    {}    {}    {}    {}",
                        display(&a["id"]),
                        display(&a["name"]),
                        string(&a["icon"]),
                        string(&a["sideIcon"]),
                        display(&a["nameHash"]),
                        display(&a["descHash"])
                    )
                })
                .collect()
        } else {
            array(&self.doc["rows"])
                .iter()
                .map(|row| {
                    array(row)
                        .iter()
                        .map(display)
                        .collect::<Vec<_>>()
                        .join("    ")
                })
                .collect()
        };
        self.visible = (0..self.records.len()).collect();
    }
    fn filter(&mut self, q: &str) {
        let q = q.trim().to_lowercase();
        self.visible = self
            .records
            .iter()
            .enumerate()
            .filter(|(_, row)| row.to_lowercase().contains(&q))
            .map(|(i, _)| i)
            .collect();
        self.row_scroll.scroll_to_item(0, ScrollStrategy::Top);
    }
    pub fn receive(&mut self, p: Value, cx: &mut Context<Self>) {
        if number(&p["revision"]) != self.revision {
            return;
        }
        if p["type"] == "nativeAvatarText" {
            let updated: HashMap<_, _> = array(&p["avatars"])
                .iter()
                .map(|r| (number(&r["id"]), r))
                .collect();
            if let Some(rows) = self.doc["avatars"].as_array_mut() {
                for a in rows {
                    if let Some(native) = updated.get(&number(&a["id"])) {
                        for k in ["name", "description"] {
                            if native[k].is_string() {
                                a[k] = native[k].clone();
                            }
                        }
                    }
                }
            }
            self.doc["nativeSource"] = p["source"].clone();
            self.doc["nativeNotice"] = p["notice"].clone();

            self.index();
            let q = self.input.read(cx).text.trim().to_lowercase();
            self.visible
                .retain(|&i| self.records[i].to_lowercase().contains(&q));
        } else if p["type"] == "avatarSkills"
            && self.skills.is_object()
            && self.skills["avatarId"] == p["avatarId"]
            && self.skills["depotId"] == p["depotId"]
        {
            self.skill_result = p;
            self.skill = 0;
            self.level = 0;
        } else if p["type"] == "nativePromotions"
            && self.promotions.is_object()
            && self.promotions["kind"] == p["kind"]
            && (self.promotions["id"] == p["id"]
                || self.promotions["id"] == 0 && self.promotions["groupId"] == p["groupId"])
        {
            self.stage = array(&p["stages"])
                .iter()
                .position(|v| v["level"] == 1)
                .unwrap_or(0);
            self.promotion_result = p;
        }
        cx.notify();
    }
    fn control(
        &self,
        id: impl Into<ElementId>,
        text: impl Into<SharedString>,
        active: bool,
        action: impl Fn(&mut Self, &mut Context<Self>) + 'static,
        cx: &Context<Self>,
    ) -> Stateful<Div> {
        div()
            .id(id)
            .px(px(5.))
            .py(px(2.))
            .rounded_sm()
            .border_1()
            .border_color(rgb(BORDER))
            .bg(rgb(if active { SELECTED } else { RAISED }))
            .hover(|d| d.bg(rgb(HOVER)))
            .cursor_pointer()
            .child(text.into())
            .on_click(cx.listener(move |s, _, _, cx| {
                action(s, cx);
                cx.notify();
            }))
    }
    fn disclosure(
        &self,
        id: String,
        title: impl Into<SharedString>,
        content: impl FnOnce() -> Div,
        cx: &Context<Self>,
    ) -> Div {
        let open = self.expanded.contains(&id);
        div()
            .my(px(4.))
            .child(
                div()
                    .id(SharedString::from(id.clone()))
                    .flex()
                    .gap(px(4.))
                    .items_center()
                    .cursor_pointer()
                    .child(if open { "▾" } else { "▸" })
                    .child(title.into())
                    .on_click(cx.listener(move |s, _, _, cx| {
                        if !s.expanded.remove(&id) {
                            s.expanded.insert(id.clone());
                        }
                        cx.notify();
                    })),
            )
            .when(open, |d| d.child(content()))
    }
    fn select(
        &self,
        key: Choice,
        label: &'static str,
        values: Vec<String>,
        selected: usize,
        cx: &Context<Self>,
    ) -> Div {
        let open = self.choice == Some(key);
        div()
            .my(px(5.))
            .flex()
            .items_center()
            .gap(px(5.))
            .child(label)
            .child(
                div()
                    .id(SharedString::from(format!("select-{key:?}")))
                    .relative()
                    .flex()
                    .items_center()
                    .gap(px(9.))
                    .px(px(5.))
                    .py(px(2.))
                    .bg(rgb(RAISED))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .child(values.get(selected).cloned().unwrap_or_default())
                    .child("⌄")
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.choice = if open { None } else { Some(key) };
                        cx.notify();
                    }))
                    .when(open, |d| {
                        d.child(
                            deferred(
                                anchored().snap_to_window().child(
                                    div()
                                        .id("bin-select-list")
                                        .occlude()
                                        .max_h(px(240.))
                                        .min_w(px(90.))
                                        .overflow_y_scroll()
                                        .bg(rgb(INPUT))
                                        .border_1()
                                        .border_color(rgb(BORDER))
                                        .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                                            s.choice = None;
                                            cx.notify();
                                        }))
                                        .children(values.into_iter().enumerate().map(|(i, l)| {
                                            div()
                                                .id(("pick", i))
                                                .px(px(7.))
                                                .py(px(3.))
                                                .hover(|d| d.bg(rgb(HOVER)))
                                                .child(l.clone())
                                                .on_click(cx.listener(move |s, _, _, cx| {
                                                    match key {
                                                        Choice::Skill => {
                                                            s.skill = i;
                                                            s.level = 0;
                                                        }
                                                        Choice::Level => s.level = i,
                                                        Choice::Stage => s.stage = i,
                                                        Choice::ByteSource => s.xor = i == 1,
                                                        Choice::Depot => {
                                                            if let Some(id) =
                                                                l.split('（').next().and_then(|v| {
                                                                    v.parse::<usize>().ok()
                                                                })
                                                            {
                                                                s.skills["depotId"] = json!(id);
                                                                s.skill_result = Value::Null;
                                                                s.send(s.skills.clone());
                                                            }
                                                        }
                                                    }
                                                    s.choice = None;
                                                    cx.stop_propagation();
                                                    cx.notify();
                                                }))
                                        })),
                                ),
                            )
                            .priority(2),
                        )
                    }),
            )
    }
    fn import(&self, cx: &Context<Self>) -> Stateful<Div> {
        self.control(
            "import-text",
            "导入简中 TextMap…",
            false,
            |s, _| s.send(json!({"type":"previewImportTextMap"})),
            cx,
        )
    }
    fn toggle_skill(&mut self, avatar: usize, depot: usize) {
        if self.skills["avatarId"] == avatar as u64
            && (avatar > 0 || self.skills["depotId"] == depot as u64)
        {
            self.skills = Value::Null;
        } else {
            self.skills = json!({"type":"previewAvatarSkills","avatarId":avatar,"depotId":depot});
            self.send(self.skills.clone());
        }
        self.skill_result = Value::Null;
        self.choice = None;
    }
    fn toggle_promotion(&mut self, kind: &str, id: usize, group: usize) {
        let cmd = json!({"type":"previewPromotions","kind":kind,"id":id,"groupId":group});
        if self.promotions == cmd {
            self.promotions = Value::Null;
        } else {
            self.promotions = cmd;
            self.send(self.promotions.clone());
        }
        self.promotion_result = Value::Null;
        self.choice = None;
    }
    fn skill_panel(&self, avatar: &Value, cx: &Context<Self>) -> Div {
        let r = &self.skill_result;
        let depot = number(&self.skills["depotId"]);
        let mut d = linked_panel();
        let mut ids = vec![];
        for id in std::iter::once(&avatar["depotId"]).chain(array(&avatar["candidates"])) {
            let id = number(id);
            if id > 0 && !ids.contains(&id) {
                ids.push(id);
            }
        }
        if ids.len() > 1 {
            d = d.child(
                self.select(
                    Choice::Depot,
                    "技能组",
                    ids.iter()
                        .enumerate()
                        .map(|(i, id)| format!("{id}{}", if i == 0 { "（默认）" } else { "" }))
                        .collect(),
                    ids.iter().position(|id| *id == depot).unwrap_or(0),
                    cx,
                ),
            );
        } else {
            d = d.child(format!("技能组 {depot}"));
        }
        if r.is_null() {
            return d.child("正在读取客户端技能数据…");
        }
        d = d.children(array(&r["notices"]).iter().map(|v| div().child(display(v))));
        if r["source"].is_string() {
            d = d.child(self.disclosure(
                "skill-source".into(),
                "技能简中来源",
                || div().child(display(&r["source"])),
                cx,
            ));
        }
        let skills = array(&r["skills"]);
        let passives = array(&r["passives"]);
        let missing = if r["source"].is_string() || self.doc["mapSource"].is_string() {
            "当前 TextMap 未收录"
        } else {
            "待导入简中 TextMap"
        };
        if skills.iter().chain(passives).any(|s| {
            s["nameHash"].is_number() && !s["name"].is_string()
                || s["descHash"].is_number() && !s["description"].is_string()
        }) || skills
            .iter()
            .flat_map(|v| array(&v["levels"]))
            .flat_map(|v| array(&v["labels"]))
            .any(|v| v["hash"].is_number() && !v["text"].is_string())
        {
            d = d.child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(5.))
                    .child("部分文本尚未关联，可导入同版本的简中词典。")
                    .child(self.import(cx)),
            );
        }
        if let Some(sk) = skills.get(self.skill) {
            d = d
                .child(
                    self.select(
                        Choice::Skill,
                        "技能",
                        skills
                            .iter()
                            .map(|s| {
                                format!(
                                    "{} · {}",
                                    string(&s["slot"]),
                                    s["name"]
                                        .as_str()
                                        .map(str::to_owned)
                                        .unwrap_or_else(|| display(&s["id"]))
                                )
                            })
                            .collect(),
                        self.skill,
                        cx,
                    ),
                )
                .child(strong(
                    sk["name"]
                        .as_str()
                        .map(str::to_owned)
                        .unwrap_or_else(|| format!("技能 {}", sk["id"])),
                ))
                .child(readable(sk["description"].as_str().unwrap_or(missing)))
                .child(muted(format!(
                    "技能 {} · 名称哈希 {} · 描述哈希 {}",
                    sk["id"],
                    display(&sk["nameHash"]),
                    display(&sk["descHash"])
                )));
            if sk["icon"].is_string() || sk["cooldown"].is_number() {
                d = d.child(muted(format!(
                    "{}{}",
                    string(&sk["icon"]),
                    if sk["cooldown"].is_number() {
                        format!(" · 配置冷却 {} 秒", sk["cooldown"])
                    } else {
                        String::new()
                    }
                )));
            }
            let levels = array(&sk["levels"]);
            if let Some(rank) = levels.get(self.level) {
                d = d.child(
                    self.select(
                        Choice::Level,
                        "天赋等级",
                        levels
                            .iter()
                            .map(|v| format!("{} 级", v["level"]))
                            .collect(),
                        self.level,
                        cx,
                    ),
                );
                let labels = array(&rank["labels"]);
                let items: Vec<_> = labels.iter().filter_map(|v| v["text"].as_str()).collect();
                if items.is_empty() {
                    d = d.child("当前词典中没有可显示的倍率模板，可展开原始参数。");
                }
                for template in items {
                    let text = attribute(template, &rank["parameters"]);
                    let (name, value) = text.split_once('|').unwrap_or((&text, ""));
                    d = d.child(
                        div()
                            .max_w(px(546.))
                            .flex()
                            .justify_between()
                            .py(px(3.))
                            .border_b_1()
                            .border_color(rgb(BORDER))
                            .child(name.to_owned())
                            .child(value.to_owned()),
                    );
                }
                d = d.child(self.disclosure(
                    "skill-raw".into(),
                    "原始参数与文本哈希",
                    || {
                        div()
                            .child(format!(
                                "天赋组 {} · 等级记录 {}",
                                sk["groupId"], rank["id"]
                            ))
                            .child(format!(
                                "paramList（从 1 开始） · {}",
                                join(&rank["parameters"])
                            ))
                            .children(labels.iter().filter(|v| v["text"].is_string()).map(|v| {
                                div().child(format!("{} · {}", v["hash"], string(&v["text"])))
                            }))
                            .child(muted(format!(
                                "paramDescList · {}",
                                labels
                                    .iter()
                                    .map(|v| display(&v["hash"]))
                                    .collect::<Vec<_>>()
                                    .join("，")
                            )))
                    },
                    cx,
                ));
            } else if number(&sk["groupId"]) > 0 {
                d = d.child(format!("天赋组 {} 未找到等级记录。", sk["groupId"]));
            }
        }
        if !passives.is_empty() {
            d = d.child(self.disclosure(
                "passives".into(),
                format!("固有天赋（{}）", passives.len()),
                || {
                    div().children(passives.iter().map(|p| {
                        div()
                            .child(strong(format!(
                                "{}  突破等级 {}",
                                p["name"]
                                    .as_str()
                                    .map(str::to_owned)
                                    .unwrap_or_else(|| format!("天赋组 {}", p["groupId"])),
                                p["promoteLevel"]
                            )))
                            .child(readable(p["description"].as_str().unwrap_or(missing)))
                            .child(muted(format!(
                                "天赋组 {} · 名称哈希 {} · 描述哈希 {}",
                                p["groupId"],
                                display(&p["nameHash"]),
                                display(&p["descHash"])
                            )))
                    }))
                },
                cx,
            ));
        }
        if skills.is_empty() && passives.is_empty() && array(&r["notices"]).is_empty() {
            d = d.child("该技能组没有非空的主动或固有技能槽。");
        }
        d
    }
    fn promotion_panel(&self, cx: &Context<Self>) -> Div {
        let r = &self.promotion_result;
        let mut d = linked_panel();
        if r.is_null() {
            return d.child("正在读取突破材料与获取途径…");
        }
        d = d
            .child(format!("突破组 {}", r["groupId"]))
            .children(array(&r["notices"]).iter().map(|n| div().child(display(n))));
        if r["source"].is_string() || r["tableSource"].is_string() {
            d = d.child(self.disclosure(
                "promotion-source".into(),
                "数据与简中来源",
                || {
                    div()
                        .child(string(&r["tableSource"]).to_owned())
                        .child(string(&r["source"]).to_owned())
                },
                cx,
            ));
        }
        let stages = array(&r["stages"]);
        if stages.iter().flat_map(|v| array(&v["items"])).any(|v| {
            !v["name"].is_string()
                || v["descHash"].is_number() && !v["description"].is_string()
                || array(&v["dungeons"]).iter().any(|v| !v["name"].is_string())
        }) {
            d = d.child(
                div()
                    .flex()
                    .gap(px(5.))
                    .items_center()
                    .child("部分材料或获取途径尚未关联原文，可导入同版本的简中词典。")
                    .child(self.import(cx)),
            );
        }
        if let Some(stage) = stages.get(self.stage) {
            d = d
                .child(
                    self.select(
                        Choice::Stage,
                        "突破阶段",
                        stages
                            .iter()
                            .map(|s| {
                                format!(
                                    "{} · 等级上限 {}",
                                    if s["level"] == 0 {
                                        "初始阶段".into()
                                    } else {
                                        format!("突破 {}", s["level"])
                                    },
                                    s["unlockMaxLevel"]
                                )
                            })
                            .collect(),
                        self.stage,
                        cx,
                    ),
                )
                .child(format!(
                    "等级上限 {}{} · 摩拉 {}",
                    stage["unlockMaxLevel"],
                    if number(&stage["requiredPlayerLevel"]) > 0 {
                        format!(" · 所需冒险等阶 {}", stage["requiredPlayerLevel"])
                    } else {
                        String::new()
                    },
                    chrome::grouped(number(&stage["coinCost"]))
                ));
            if array(&stage["items"]).is_empty() {
                d = d.child("本阶段没有配置材料消耗。");
            }
            for m in array(&stage["items"]) {
                let mut material = div()
                    .py(px(8.))
                    .border_t_1()
                    .border_color(rgb(BORDER))
                    .child(
                        div()
                            .max_w(px(546.))
                            .flex()
                            .justify_between()
                            .child(strong(
                                m["name"]
                                    .as_str()
                                    .map(str::to_owned)
                                    .unwrap_or_else(|| format!("材料 {}", m["id"])),
                            ))
                            .child(format!("× {}", chrome::grouped(number(&m["count"])))),
                    )
                    .child(readable(string(&m["description"])))
                    .when(m["name"].is_null(), |d| {
                        d.child(muted(format!(
                            "名称未关联 · 文本哈希 {}",
                            display(&m["nameHash"])
                        )))
                    })
                    .child(strong("游戏内获取途径"));
                for src in array(&m["sources"]) {
                    material = material.child(format!("  •  {}", readable(string(src))));
                }
                if array(&m["sources"]).is_empty() {
                    material = material.child(if array(&m["sourceHashes"]).is_empty() {
                        "当前材料来源配置未提供文字说明。"
                    } else {
                        "未获得可显示的获取途径文本，可核对下方哈希或补充同版本词典。"
                    });
                }
                for v in array(&m["dungeons"]) {
                    material = material.child(format!(
                        "秘境 · {}",
                        v["name"]
                            .as_str()
                            .map(str::to_owned)
                            .unwrap_or_else(|| format!(
                                "ID {} · 文本哈希 {}",
                                v["id"],
                                display(&v["nameHash"])
                            ))
                    ));
                }
                material = material.child(self.disclosure(
                    format!("material-{}", m["id"]),
                    "字段与关联证据",
                    || {
                        div()
                            .child(format!(
                                "材料 ID {} · 数量 {} · 材料记录 {}",
                                m["id"],
                                m["count"],
                                offset(&m["offset"])
                            ))
                            .child(format!(
                                "名称哈希 {} · 描述哈希 {}",
                                display(&m["nameHash"]),
                                display(&m["descHash"])
                            ))
                            .child(string(&m["icon"]).to_owned())
                            .child(format!("来源字段偏移 {}", offset(&m["sourceOffset"])))
                            .child(format!("来源文本哈希 {}", join(&m["sourceHashes"])))
                            .child(format!(
                                "秘境 ID {}",
                                array(&m["dungeons"])
                                    .iter()
                                    .map(|v| display(&v["id"]))
                                    .collect::<Vec<_>>()
                                    .join("，")
                            ))
                    },
                    cx,
                ));
                d = d.child(material);
            }
            d = d.child(self.disclosure(
                "stage-evidence".into(),
                "突破记录证据",
                || {
                    div().child(format!(
                        "突破组 {} · 阶段 {} · 记录偏移 {}",
                        r["groupId"],
                        stage["level"],
                        offset(&stage["offset"])
                    ))
                },
                cx,
            ));
        } else if array(&r["notices"]).is_empty() {
            d = d.child("未找到可解析的突破记录。");
        }
        d
    }
    fn avatar(&self, i: usize, cx: &Context<Self>) -> Stateful<Div> {
        let a = &self.doc["avatars"][i];
        let id = number(&a["id"]);
        let depot = number(&a["depotId"]);
        let has_map = self.doc["mapSource"].is_string();
        let name = a["name"].as_str().unwrap_or_else(|| string(&a["icon"]));
        let mut d = div()
            .id(("avatar", id))
            .py(px(8.))
            .border_b_1()
            .border_color(rgb(BORDER))
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(5.))
                    .child(strong(name.to_owned()))
                    .child(muted(format!("#{id} · {}", offset(&a["idOffset"])))),
            );
        let missing = if has_map { "未收录" } else { "待导入" };
        for (k, val) in [
            (
                "nameTextMapHash",
                format!(
                    "{} · {} · {}",
                    a["nameHash"],
                    offset(&a["nameOffset"]),
                    a["name"].as_str().unwrap_or(missing)
                ),
            ),
            (
                "descTextMapHash",
                format!(
                    "{} · {}\n{}",
                    a["descHash"],
                    offset(&a["descOffset"]),
                    a["description"].as_str().unwrap_or(missing)
                ),
            ),
            ("iconName", display(&a["icon"])),
            ("sideIconName", display(&a["sideIcon"])),
            ("skillDepotId", depot.to_string()),
            ("avatarPromoteId", display(&a["promoteId"])),
            ("候选技能组", join(&a["candidates"])),
        ] {
            if k == "avatarPromoteId" && number(&a["promoteId"]) == 0
                || k == "候选技能组" && val.is_empty()
            {
                continue;
            }
            d = d.child(
                div()
                    .flex()
                    .gap(px(10.))
                    .py(px(1.5))
                    .child(muted(k).w(px(118.)).whitespace_nowrap().flex_none())
                    .child(div().flex_1().child(val)),
            );
        }
        if self.doc["nativeSource"].is_string()
            && (a["name"].is_string() || a["description"].is_string())
        {
            d = d.child(self.disclosure(
                format!("native-{id}"),
                "本机简中来源",
                || muted(display(&self.doc["nativeSource"])),
                cx,
            ));
        }
        let skill = self.skills["avatarId"] == id as u64;
        let promo = self.promotions["id"] == id as u64 && self.promotions["kind"] == "avatar";
        let mut actions = div().flex().items_center();
        if a["canPreviewSkills"] == true {
            actions = actions.child(
                self.control(
                    ("avatar-skills", i),
                    if skill {
                        "收起技能"
                    } else {
                        "查看技能"
                    },
                    false,
                    move |s, _| s.toggle_skill(id, depot),
                    cx,
                )
                .mt(px(6.))
                .w_auto(),
            );
        }
        if skill {
            d = d.child(actions).child(self.skill_panel(a, cx));
            actions = div().flex().items_center();
        }
        if number(&a["promoteId"]) > 0 {
            actions = actions.child(
                self.control(
                    ("avatar-promo", i),
                    if promo {
                        "收起突破材料"
                    } else {
                        "查看突破材料"
                    },
                    false,
                    move |s, _| s.toggle_promotion("avatar", id, 0),
                    cx,
                )
                .mt(px(6.)),
            );
        }
        d = d.child(actions);
        if promo {
            d = d.child(self.promotion_panel(cx));
        }
        d
    }
}
fn muted(v: impl Into<SharedString>) -> Div {
    div().text_color(rgb(MUTED)).child(v.into())
}
fn strong(v: impl Into<SharedString>) -> Div {
    div()
        .font_weight(FontWeight::SEMIBOLD)
        .text_size(px(14.))
        .child(v.into())
}
fn linked_panel() -> Div {
    div()
        .my(px(8.))
        .py(px(8.))
        .px(px(12.))
        .border_l_2()
        .border_color(rgb(BORDER))
}
fn join(v: &Value) -> String {
    array(v).iter().map(display).collect::<Vec<_>>().join("，")
}
fn offset(v: &Value) -> String {
    v.as_u64()
        .map(|n| format!("0x{n:04X}"))
        .unwrap_or_else(|| "未定位".into())
}
fn byte_source(n: usize) -> String {
    if n == 0 {
        "原始负载".into()
    } else {
        format!("XOR 0x{n:02X}")
    }
}
fn heading(v: &str) -> Div {
    strong(v.to_owned()).mt(px(14.)).mb(px(5.))
}
fn cell(text: String, heading: bool) -> Div {
    div()
        .flex_1()
        .min_w_0()
        .px(px(6.))
        .py(px(3.))
        .border_b_1()
        .border_color(rgb(BORDER))
        .when(heading, |d| d.font_weight(FontWeight::SEMIBOLD))
        .truncate()
        .child(text)
}
impl Render for BinData {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let doc = &self.doc;
        let mut d = div()
            .id("bin-report")
            .track_scroll(&self.report_scroll)
            .size_full()
            .overflow_y_scroll()
            .px(px(16.))
            .pt(px(14.))
            .pb(px(22.))
            .text_size(px(13.))
            .line_height(px(19.5))
            .child(
                div()
                    .text_size(px(18.))
                    .line_height(px(27.))
                    .font_weight(FontWeight::SEMIBOLD)
                    .child(display(&doc["title"])),
            )
            .child(muted(format!(
                "{} · {} 字节",
                byte_source(number(&doc["selectedKey"])),
                chrome::grouped(number(&doc["length"]))
            )))
            .child(div().my(px(4.)).child(display(&doc["evidence"])));
        if doc["assetPath"].is_string() {
            d = d.child(muted(format!("索引路径 · {}", string(&doc["assetPath"]))));
        }
        if number(&doc["scanLimit"]) > 0 {
            d = d.child(muted(format!(
                "特效引用探测限于前 {} 字节。",
                chrome::grouped(number(&doc["scanLimit"]))
            )));
        }
        if number(&doc["jsonLimit"]) > 0 {
            d = d.child(muted(format!(
                "负载超过 {} 字节，已跳过完整 JSON 校验。",
                chrome::grouped(number(&doc["jsonLimit"]))
            )));
        }
        if doc["rows"].is_array() {
            let count = self.visible.len();
            let action = doc["depotIds"].is_array()
                || doc["weaponIds"].is_array()
                || doc["promotionGroups"].is_array();
            d = d
                .child(heading("配置记录"))
                .child(
                    div()
                        .my(px(6.))
                        .flex()
                        .items_center()
                        .gap(px(5.))
                        .child("查找字段")
                        .child(div().w(px(192.)).child(self.input.clone())),
                )
                .child(muted(format!(
                    "共 {} 行{}。",
                    chrome::grouped(self.records.len()),
                    if self.input.read(cx).text.trim().is_empty() {
                        String::new()
                    } else {
                        format!("，匹配 {} 行", chrome::grouped(count))
                    }
                )))
                .child(
                    div()
                        .flex()
                        .children(
                            array(&doc["columns"])
                                .iter()
                                .map(|v| cell(display(v), true)),
                        )
                        .when(action, |d| d.child(cell("操作".into(), true))),
                )
                .child(
                    uniform_list(
                        "bin-rows",
                        count,
                        cx.processor(move |s, r: std::ops::Range<usize>, _, cx| {
                            r.map(|j| {
                                let i = s.visible[j];
                                let row = &s.doc["rows"][i];
                                let id = number(&row[0]);
                                div()
                                    .id(("bin-row", i))
                                    .h(px(28.))
                                    .flex()
                                    .items_center()
                                    .children(array(row).iter().map(|v| cell(display(v), false)))
                                    .when(action, |d| {
                                        let mut a = div().flex_1().min_w_0();
                                        if array(&s.doc["depotIds"]).contains(&row[0]) {
                                            a = a.child(s.control(
                                                ("view-skills", i),
                                                if s.skills["depotId"] == row[0] {
                                                    "收起技能"
                                                } else {
                                                    "查看技能"
                                                },
                                                false,
                                                move |s, _| s.toggle_skill(0, id),
                                                cx,
                                            ));
                                        }
                                        let kind = if array(&s.doc["weaponIds"]).contains(&row[0]) {
                                            Some(("weapon".into(), id, 0))
                                        } else if array(&s.doc["promotionGroups"]).contains(&row[0])
                                        {
                                            Some((
                                                string(&s.doc["promotionKind"]).to_owned(),
                                                0,
                                                id,
                                            ))
                                        } else {
                                            None
                                        };
                                        if let Some((kind, id, group)) = kind {
                                            a = a.child(s.control(
                                                ("view-promo", i),
                                                if s.promotions["id"] == id as u64
                                                    && s.promotions["groupId"] == group as u64
                                                {
                                                    "收起突破材料"
                                                } else {
                                                    "查看突破材料"
                                                },
                                                false,
                                                move |s, _| s.toggle_promotion(&kind, id, group),
                                                cx,
                                            ));
                                        }
                                        d.child(a)
                                    })
                            })
                            .collect()
                        }),
                    )
                    .track_scroll(&self.row_scroll)
                    .h(px((count as f32 * 28.)
                        .min((f32::from(w.viewport_size().height) - 146.) * 0.6)))
                    .w_full(),
                );
            if self.skills.is_object() {
                d = d.child(self.skill_panel(&Value::Null, cx));
            }
            if self.promotions.is_object() {
                d = d.child(self.promotion_panel(cx));
            }
        }
        if !array(&doc["fields"]).is_empty() {
            d = d
                .child(heading(if doc["recognized"] == true {
                    "已解析字段"
                } else {
                    "字段线索"
                }))
                .child(
                    div().flex().children(
                        ["长度前缀偏移", "字节数", "字段", "特效引用"]
                            .into_iter()
                            .filter(|k| *k != "字段" || doc["recognized"] == true)
                            .map(|k| cell(k.into(), true)),
                    ),
                )
                .children(array(&doc["fields"]).iter().map(|v| {
                    div()
                        .flex()
                        .child(cell(offset(&v["offset"]), false))
                        .child(cell(display(&v["length"]), false))
                        .when(doc["recognized"] == true, |d| {
                            d.child(cell(display(&v["field"]), false))
                        })
                        .child(cell(display(&v["name"]), false))
                }));
            if array(&doc["fields"]).len() < number(&doc["totalFields"]) {
                d = d.child(format!("已显示前 {} 条。", array(&doc["fields"]).len()));
            }
        }
        if doc["avatars"].is_array() || !array(&doc["links"]).is_empty() {
            let avatars = doc["avatars"].is_array();
            d = d.child(heading(if avatars {
                "角色记录"
            } else {
                "简体中文原文"
            }));
            if doc["mapSource"].is_string() {
                d = d.child(self.disclosure(
                    "map-source".into(),
                    "简中 TextMap 来源",
                    || muted(display(&doc["mapSource"])),
                    cx,
                ));
            } else {
                d = d.child(div().flex().child(self.import(cx)));
            }
            if avatars {
                if doc["nativeAvatarText"] == true {
                    d = d.child(muted(
                        doc["nativeNotice"]
                            .as_str()
                            .unwrap_or("正在读取可关联的本机简中原文…")
                            .to_owned(),
                    ));
                }
                d = d.child(
                    div()
                        .flex()
                        .items_center()
                        .gap(px(5.))
                        .my(px(6.))
                        .child("查找角色")
                        .child(div().w(px(192.)).child(self.input.clone())),
                );
                if self.visible.is_empty() {
                    d = d.child(muted("没有匹配的角色。"));
                }
                d = d.children(self.visible.iter().map(|&i| self.avatar(i, cx)));
            } else {
                d = d
                    .child(
                        div().flex().children(
                            ["字段", "文本哈希", "简体中文"].map(|k| cell(k.into(), true)),
                        ),
                    )
                    .children(array(&doc["links"]).iter().map(|v| {
                        div()
                            .flex()
                            .child(cell(
                                format!(
                                    "{}{}",
                                    string(&v["path"]),
                                    if v["length"].is_number() {
                                        format!(" · {} 字节", v["length"])
                                    } else {
                                        String::new()
                                    }
                                ),
                                false,
                            ))
                            .child(cell(display(&v["hash"]), false))
                            .child(cell(
                                v["translation"]
                                    .as_str()
                                    .unwrap_or(if doc["mapSource"].is_string() {
                                        "未收录"
                                    } else {
                                        "待导入"
                                    })
                                    .to_owned(),
                                false,
                            ))
                    }));
            }
        }
        if doc["json"].is_string() {
            d = d
                .child(heading("JSON 字段"))
                .child(div().p(px(8.)).child(display(&doc["json"])));
        }
        d = d.child(
            div()
                .id("hex-details")
                .mt(px(14.))
                .pt(px(8.))
                .border_t_1()
                .border_color(rgb(BORDER))
                .cursor_pointer()
                .child(strong(if self.hex {
                    "▾  十六进制与 ASCII"
                } else {
                    "▸  十六进制与 ASCII"
                }))
                .on_click(cx.listener(|s, _, _, cx| {
                    s.hex = !s.hex;
                    cx.notify();
                })),
        );
        if self.hex {
            let key = number(&doc["configuredKey"]);
            if key > 0 {
                d = d.child(self.select(
                    Choice::ByteSource,
                    "字节来源",
                    vec![byte_source(0), byte_source(key)],
                    usize::from(self.xor),
                    cx,
                ));
            }
            if self.bytes.len() < number(&doc["length"]) {
                d = d.child(muted(format!(
                    "显示前 {} 字节。",
                    chrome::grouped(self.bytes.len())
                )));
            }
            let xor = if self.xor { key as u8 } else { 0 };
            let mut out = String::new();
            for (i, row) in self.bytes.chunks(16).enumerate() {
                use std::fmt::Write;
                let hex = row
                    .iter()
                    .map(|b| format!("{:02X}", b ^ xor))
                    .collect::<Vec<_>>()
                    .join(" ");
                let chars = row
                    .iter()
                    .map(|b| match b ^ xor {
                        x @ 32..=126 => x as char,
                        _ => '.',
                    })
                    .collect::<String>();
                let _ = writeln!(out, "{:08X}  {hex:<47}  |{chars}|", i * 16);
            }
            d = d.child(
                div()
                    .id("hex-text")
                    .my(px(6.))
                    .p(px(8.))
                    .overflow_x_scroll()
                    .whitespace_nowrap()
                    .child(if out.is_empty() {
                        "负载为空。".into()
                    } else {
                        out
                    }),
            );
        }
        d
    }
}
#[cfg(test)]
mod tests {
    use super::attribute;
    use serde_json::json;

    #[test]
    fn talent_attributes_use_the_template_index_precision_and_unit() {
        assert_eq!(
            attribute(
                "伤害|{param2:F1P}，冷却 {param1:F1} 秒",
                &json!([6.0, 1.912])
            ),
            "伤害|191.2%，冷却 6.0 秒"
        );
    }
}
