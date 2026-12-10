use super::*;

pub(super) struct Panels {
    pub name: String,
    scroll: ScrollHandle,
    pub map_width: f32,
    pub map_columns: [f32; 5],
    pub map_narrow: bool,
    pub side_width: f32,
    pub advanced: bool,
    pub about_license: bool,
    pub popover: String,
    pub field_position: Point<Pixels>,
    pub field_width: f32,
    option_inputs: HashMap<String, Entity<Search>>,
    map_fields: Vec<Entity<Search>>,
    pub state: Value,
    pub query: Value,
    search_timer: Option<Task<()>>,
    pub selection: Value,
    field: Option<Field>,
    pub input: Entity<Search>,
    pub map_search: Entity<Search>,
}

struct Field {
    command: Value,
    kind: String,
    options: Vec<Value>,
}

impl Panels {
    pub fn scroll_to_top(&self) {
        self.scroll.set_offset(Default::default());
    }
    pub fn field_open(&self) -> bool {
        self.field.is_some()
    }
    pub fn map_empty_message(&self) -> &'static str {
        let q = &self.query;
        if self.search_timer.is_some()
            || self.state["busy"] == true
            || self.state["updating"] == true
        {
            ""
        } else if !string(&self.state["queryError"]).is_empty() {
            "请修改搜索条件后重试。"
        } else if !string(&q["text"]).trim().is_empty()
            || !array(&q["types"]).is_empty()
            || q["regex"] == true
            || array(&q["fields"])
                .iter()
                .any(|v| !string(v).trim().is_empty())
        {
            "没有匹配的条目。可以清除筛选或缩短搜索词。"
        } else if number(&self.state["compare"]) > 0 {
            "此比较分组没有条目。"
        } else {
            "这份映射没有资源条目。"
        }
    }
    pub fn dismiss_field(&mut self) {
        self.field = None;
    }
    pub fn new(cx: &mut Context<Studio>) -> Self {
        let input = cx.new(Search::new);
        let map_search = cx.new(|cx| {
            let mut input = Search::labeled("搜索名称、容器路径、源文件、路径 ID 或哈希", true, cx);
            input.height = 34.;
            input
        });
        cx.subscribe(&map_search, |s, _, e: &search::Edited, cx| {
            s.dialog.query["text"] = json!(e.0);
            s.queue_map_search(cx);
        })
        .detach();
        let map_fields = (0..5)
            .map(|i| {
                let input = cx.new(|cx| {
                    let mut field = Search::new(cx);
                    field.height = 29.;
                    field
                });
                cx.subscribe(&input, move |s, _, e: &search::Edited, cx| {
                    if s.dialog.query["fields"].is_array() {
                        s.dialog.query["fields"][i] = json!(e.0);
                        s.queue_map_search(cx);
                    }
                })
                .detach();
                input
            })
            .collect();
        cx.subscribe(&input, |s, _, v: &search::Submit, cx| {
            s.apply_field(&v.0, None, cx)
        })
        .detach();
        cx.subscribe(&map_search, |s, _, v: &search::Submit, _| {
            s.filter_map("text", json!(v.0))
        })
        .detach();
        Self {
            name: String::new(),
            scroll: Default::default(),
            map_width: 0.,
            map_columns: [0.; 5],
            map_narrow: false,
            side_width: 0.,
            advanced: false,
            about_license: false,
            popover: String::new(),
            field_position: Default::default(),
            field_width: 230.,
            option_inputs: HashMap::new(),
            map_fields,
            state: Value::Null,
            query: Value::Null,
            search_timer: None,
            selection: Value::Null,
            field: None,
            input,
            map_search,
        }
    }
    pub fn open(&self) -> bool {
        !self.name.is_empty() || self.field.is_some()
    }
}

const GROUPS: &[(&str, &[&str])] = &[
    (
        "资源导出",
        &[
            "assetGroupOptions",
            "restoreExtensionName",
            "openAfterExport",
            "minimalAssetMap",
            "converttexture",
            "tobmp",
            "topng",
            "tojpg",
            "totga",
            "enableHDR",
            "convertAudio",
            "encrypted",
            "key",
        ],
    ),
    (
        "Unity 资源类型",
        &["typesComboBox", "canParseCheckBox", "canExportCheckBox"],
    ),
    (
        "UV 映射",
        &["uvsComboBox", "uvTypesComboBox", "uvEnabledCheckBox"],
    ),
    ("纹理映射", &["texNameComboBox", "texTypeComboBox"]),
    (
        "FBX",
        &[
            "fbxFormat",
            "fbxVersion",
            "exportAllNodes",
            "exportMaterials",
            "exportSkins",
            "exportAnimations",
            "exportBlendShape",
            "collectAnimations",
            "castToBone",
            "eulerFilter",
            "filterPrecision",
            "boneSize",
            "scaleFactor",
        ],
    ),
];
fn option_label<'a>(id: &'a str, f: &'a Value) -> &'a str {
    match id {
        "assetGroupOptions" => "导出分组方式",
        "typesComboBox" => "Unity 资源类型",
        "uvsComboBox" => "UV 通道",
        "uvTypesComboBox" | "texTypeComboBox" => "映射类型",
        "texNameComboBox" => "纹理名称",
        "key" => "密钥（十六进制）",
        "fbxFormat" => "FBX 格式",
        "fbxVersion" => "FBX 版本",
        "filterPrecision" => "滤波精度",
        "boneSize" => "骨骼尺寸",
        "scaleFactor" => "缩放系数",
        _ => f["text"].as_str().unwrap_or(id),
    }
}
impl Studio {
    pub(super) fn panel_event(&mut self, p: &Value, cx: &mut Context<Self>) -> bool {
        match string(&p["type"]) {
            "dialog" => {
                self.dialog.name = string(&p["view"]).into();
                self.dialog.field = None;
                self.dialog.advanced = false;
                self.dialog.about_license = false;
                self.dialog.popover.clear();
                self.dialog.scroll = Default::default();
                self.dialog.option_inputs.clear();
                self.dialog.selection = Value::Null;
                self.dialog.state = Value::Null;
                self.dialog.query = Value::Null;
                self.dialog.search_timer = None;
                let ready = match self.dialog.name.as_str() {
                    "map" => "mapReady",
                    "about" => "aboutReady",
                    "export-options" => "optionsReady",
                    _ => return true,
                };
                self.send(json!({"type":ready,"view":self.dialog.name}));
                if self.dialog.name == "map" {
                    self.send(json!({"view":"map","type":"assetReady"}));
                }
            }
            "about" | "optionsState" | "mapControls" => {
                if p["type"] == "mapControls"
                    && (self.dialog.query.is_null()
                        || (p["main"].is_null() && !self.dialog.state["main"].is_null()))
                {
                    self.dialog.query = p["query"].clone();
                    self.dialog.query["fields"] = json!(
                        (0..5)
                            .map(|i| string(&p["query"]["fields"][i]))
                            .collect::<Vec<_>>()
                    );
                    self.sync_map_inputs(cx);
                    self.dialog.search_timer = None;
                    self.dialog.advanced = false;
                } else if p["type"] == "mapControls"
                    && self.dialog.search_timer.is_some()
                    && self.dialog.state["busy"] == true
                    && p["busy"] != true
                {
                    self.queue_map_search(cx);
                }
                if p["type"] == "optionsState"
                    && let Some(fields) = p["fields"].as_object()
                {
                    for (id, field) in fields {
                        let kind = string(&field["kind"]);
                        if !matches!(kind, "number" | "hex" | "combo") {
                            continue;
                        }
                        let text = match kind {
                            "hex" => format!("{:02X}", number(&field["value"])),
                            "combo" => string(&field["text"]).into(),
                            _ => field["value"].to_string(),
                        };
                        if !self.dialog.option_inputs.contains_key(id) {
                            let input = cx.new(Search::new);
                            let id = id.clone();
                            cx.subscribe(&input,{let id=id.clone();move|s,_,v:&search::Edited,_|{let f=&s.dialog.state["fields"][&id];let val=match string(&f["kind"]){
                                "number"=>v.0.parse::<f64>().ok().filter(|v|v.is_finite()&&*v>=f["min"].as_f64().unwrap_or(0.)&&*v<=f["max"].as_f64().unwrap_or(f64::MAX)).map(|x|json!(x)),
                                "hex"=>u8::from_str_radix(v.0.trim_start_matches("0x").trim_start_matches("0X"),16).ok().map(|x|json!(x)),
                                _=>Some(json!(v.0))};
                                if let Some(value)=val{s.send(json!({"type":"optionsSet","view":"export-options","field":id,"value":value}));}
                            }}).detach();
                            self.dialog.option_inputs.insert(id, input);
                        }
                        if self.dialog.state["fields"][id] != *field {
                            let input = &self.dialog.option_inputs[id];
                            let same = match kind {
                                "number" => {
                                    input.read(cx).text.parse::<f64>().ok()
                                        == field["value"].as_f64()
                                }
                                "hex" => {
                                    u8::from_str_radix(
                                        input.read(cx).text.trim_start_matches("0x"),
                                        16,
                                    )
                                    .ok()
                                    .map(u64::from)
                                        == field["value"].as_u64()
                                }
                                _ => false,
                            };
                            if !same {
                                input.update(cx, |s, cx| s.reset(text, cx));
                            }
                        }
                    }
                }
                self.dialog.state = p.clone();
            }
            "mapSelection" => {
                self.dialog.selection = p.clone();
                self.tables[3].invalidate();
            }
            _ => return false,
        }
        true
    }

    fn edit_field(
        &mut self,
        _label: &str,
        kind: &str,
        value: String,
        options: &Value,
        command: Value,
        cx: &mut Context<Self>,
    ) {
        self.dialog.input.update(cx, |s, cx| s.reset(value, cx));
        self.dialog.field = Some(Field {
            kind: kind.into(),
            options: array(options).to_vec(),
            command,
        });
        cx.notify();
    }
    pub(super) fn edit_menu(&mut self, item: &Value, cx: &mut Context<Self>) {
        self.edit_field(
            string(&item["label"]),
            if item["kind"] == "select" {
                "menu-choice"
            } else {
                "text"
            },
            string(&item["value"]).into(),
            &item["options"],
            json!({"type":"invokeMenu","id":item["id"]}),
            cx,
        );
    }
    fn apply_field(&mut self, text: &str, index: Option<usize>, cx: &mut Context<Self>) {
        let Some(f) = &self.dialog.field else {
            return;
        };
        let mut command = f.command.clone();
        let value = match f.kind.as_str() {
            "select" => index.map(|i| json!(i)),
            "hex" => u8::from_str_radix(
                text.trim()
                    .trim_start_matches("0x")
                    .trim_start_matches("0X"),
                16,
            )
            .ok()
            .map(|v| json!(v)),
            "number" => text
                .trim()
                .parse::<f64>()
                .ok()
                .filter(|v| v.is_finite())
                .map(|v| json!(v)),
            _ => Some(json!(text)),
        };
        let Some(value) = value else {
            self.status = "请输入有效的值或选择列表项。".into();
            cx.notify();
            return;
        };
        command["value"] = value;
        self.send(command);
        self.dialog.field = None;
        cx.notify();
    }
    fn sync_map_inputs(&self, cx: &mut Context<Self>) {
        self.dialog.map_search.update(cx, |s, cx| {
            s.reset(string(&self.dialog.query["text"]).into(), cx)
        });
        for (i, field) in self.dialog.map_fields.iter().enumerate() {
            field.update(cx, |s, cx| {
                s.reset(string(&self.dialog.query["fields"][i]).into(), cx)
            });
        }
    }
    fn queue_map_search(&mut self, cx: &mut Context<Self>) {
        self.dialog.search_timer = Some(cx.spawn(async move |s, cx| {
            cx.background_executor()
                .timer(std::time::Duration::from_millis(180))
                .await;
            let _ = s.update(cx, |s, cx| {
                if s.dialog.name == "map" && s.dialog.state["busy"] != true {
                    s.apply_map_query();
                }
                cx.notify();
            });
        }));
        cx.notify();
    }
    fn filter_map(&mut self, key: &str, value: Value) {
        self.dialog.query[key] = value;
        self.apply_map_query();
    }
    fn apply_map_query(&mut self) {
        self.dialog.search_timer = None;
        let mut query = self.dialog.query.clone();
        if !query.is_object() {
            return;
        }
        query["type"] = json!("mapFilter");
        query["view"] = json!("map");
        self.send(query);
    }
    pub(super) fn panel(&self, cx: &Context<Self>) -> Div {
        let (title, content) = match self.dialog.name.as_str() {
            "map" => ("资源映射浏览器", self.map_panel(cx)),
            "export-options" => ("导出选项", self.options_panel(cx)),
            "about" => ("关于 HarukaStudio", self.about_panel(cx)),
            _ => ("", div()),
        };
        div()
            .size_full()
            .flex()
            .flex_col()
            .child(
                bar(32., TITLE)
                    .pl(px(12.))
                    .border_b_1()
                    .border_color(rgb(TABS))
                    .child(div().flex_1().child(title))
                    .child(
                        div()
                            .id("close-panel")
                            .w(px(36.))
                            .h_full()
                            .flex()
                            .justify_center()
                            .items_center()
                            .text_size(px(18.))
                            .hover(|d| d.bg(rgb(HOVER)))
                            .child("×")
                            .on_click(
                                cx.listener(|s, _, _, _| s.send(json!({"type":"dialogClose"}))),
                            ),
                    ),
            )
            .child(content)
    }
    fn about_panel(&self, cx: &Context<Self>) -> Div {
        let p = &self.dialog.state;
        let mut body = div()
            .id("about-body")
            .line_height(px(18.85))
            .track_scroll(&self.dialog.scroll)
            .flex_1()
            .min_w_0()
            .min_h_0()
            .overflow_y_scroll()
            .px(px(14.))
            .bg(rgb(BG));
        if self.dialog.about_license {
            body = body.child(
                div()
                    .w_full()
                    .whitespace_normal()
                    .line_height(px(19.5))
                    .my(px(13.))
                    .child(string(&p["license"]).to_owned()),
            );
        } else {
            body = body.child(
                div()
                    .my(px(13.))
                    .child(string(&p["description"]).to_owned()),
            );
            for (key, title) in [("info", "版本"), ("credits", "特别鸣谢")] {
                body = body.child(
                    div()
                        .mt(px(16.))
                        .mb(px(5.))
                        .font_weight(FontWeight::SEMIBOLD)
                        .text_size(px(14.))
                        .child(title),
                );
                for (i, row) in array(&p[key]).iter().enumerate() {
                    body = body.child(
                        div()
                            .grid()
                            .grid_cols(3)
                            .w_full()
                            .py(px(3.))
                            .gap(px(8.))
                            .children(array(row).iter().map(|c| {
                                let id = string(&c["link"]).to_owned();
                                let label = string(&c["text"]).to_owned();
                                let start = number(&c["column"]) as i16;
                                div()
                                    .id(SharedString::from(format!("{key}/{i}/{}", c["column"])))
                                    .col_start(start)
                                    .col_end(start + number(&c["span"]).max(1) as i16)
                                    .child(label)
                                    .when(!id.is_empty(), |d| {
                                        d.underline()
                                            .text_color(rgb(ACCENT))
                                            .cursor_pointer()
                                            .on_click(cx.listener(move |s, _, _, _| {
                                                s.send(
                                                json!({"type":"aboutLink","view":"about","id":id}),
                                            )
                                            }))
                                    })
                            })),
                    );
                }
            }
            body = body
                .child(div().my(px(13.)).child("界面字体  梦源黑体简体版 W17"))
                .child(
                    div()
                        .my(px(16.))
                        .text_color(rgb(MUTED))
                        .child(string(&p["notice"]).to_owned()),
                );
        }
        div()
            .flex_1()
            .min_h_0()
            .flex()
            .flex_col()
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(12.))
                    .p(px(14.))
                    .child(img("logo").size(px(50.)))
                    .child(
                        div()
                            .child(
                                div()
                                    .text_size(px(18.))
                                    .line_height(px(25.))
                                    .font_weight(FontWeight::SEMIBOLD)
                                    .child(string(&p["title"]).to_owned()),
                            )
                            .child(
                                div()
                                    .text_color(rgb(MUTED))
                                    .child(string(&p["version"]).to_owned()),
                            ),
                    ),
            )
            .child(
                div()
                    .flex()
                    .px(px(12.))
                    .gap(px(2.))
                    .border_b_1()
                    .border_color(rgb(BORDER))
                    .children(["简介", "许可证"].into_iter().enumerate().map(|(i, l)| {
                        let active = self.dialog.about_license == (i == 1);
                        div()
                            .id(("about-tab", i))
                            .px(px(12.))
                            .py(px(6.))
                            .border_b_2()
                            .border_color(if active { rgb(ACCENT) } else { rgba(0) })
                            .child(l)
                            .on_click(cx.listener(move |s, _, w, cx| {
                                w.focus(&s.focus, cx);
                                s.dialog.about_license = i == 1;
                                s.dialog.scroll_to_top();
                                cx.notify();
                            }))
                    })),
            )
            .child(self.scrolling("about-scroll", body, &self.dialog.scroll, cx))
            .child(
                div()
                    .flex()
                    .justify_end()
                    .px(px(14.))
                    .py(px(8.))
                    .border_t_1()
                    .border_color(rgb(BORDER))
                    .child(
                        self.button(
                            "about-close",
                            "关闭",
                            false,
                            |s, _, _| s.send(json!({"type":"aboutClose","view":"about"})),
                            cx,
                        )
                        .min_w(px(70.))
                        .text_center(),
                    ),
            )
    }

    fn option_row(&self, id: &'static str, cx: &Context<Self>) -> AnyElement {
        let f = &self.dialog.state["fields"][id];
        let kind = string(&f["kind"]);
        let label = option_label(id, f).to_owned();
        let cmd = json!({"type":"optionsSet","view":"export-options","field":id});
        let row = div().flex().min_h(px(28.)).items_center().gap(px(5.));
        if matches!(kind, "check" | "radio") {
            let on = f["value"] == true;
            let radio = kind == "radio";
            let indicator = if radio {
                div()
                    .size(px(13.))
                    .rounded(px(7.))
                    .border_1()
                    .border_color(rgb(if on { ACCENT } else { MUTED }))
                    .bg(rgb(if on { ACCENT } else { RAISED }))
                    .text_color(rgb(TITLE))
                    .text_size(px(11.))
                    .line_height(px(12.))
                    .text_center()
                    .child(if on { "●" } else { "" })
            } else {
                ui::checkbox(on)
            };
            return row.id(id).when(radio, |d| d.mr(px(12.))).child(indicator).child(label)
                .on_click(cx.listener(move |s, _, _, _| s.send(json!({"type":"optionsSet","view":"export-options","field":id,"value":!on||radio}))))
                .into_any_element();
        }
        let mut row = row.child(div().w(relative(0.40)).child(label.clone()));
        if let Some(input) = self.dialog.option_inputs.get(id) {
            row = row.child(div().flex_1().min_w_0().child(input.clone()));
        }
        if matches!(kind, "select" | "combo") {
            let f = f.clone();
            let select = kind == "select";
            let bounds = std::rc::Rc::new(std::cell::Cell::new(Bounds::<Pixels>::default()));
            let layout = bounds.clone();
            row = row.child(
                div()
                    .id(id)
                    .relative()
                    .when(select, |d| d.flex_1())
                    .flex()
                    .items_center()
                    .justify_between()
                    .h(px(24.))
                    .px(px(6.))
                    .bg(rgb(INPUT))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .rounded(px(3.))
                    .when(select, |d| {
                        d.child(string(&f["options"][number(&f["value"])]).to_owned())
                    })
                    .child("⌄")
                    .child(
                        canvas(|_, _, _| (), move |b, _, _, _| layout.set(b))
                            .absolute()
                            .size_full(),
                    )
                    .on_click(cx.listener(move |s, _, _, cx| {
                        let b = bounds.get();
                        s.dialog.field_width = f32::from(b.size.width).max(100.);
                        s.dialog.field_position = point(b.left(), b.bottom());
                        s.edit_field(
                            &label,
                            if select { "select" } else { "combo" },
                            String::new(),
                            &f["options"],
                            cmd.clone(),
                            cx,
                        );
                    })),
            );
        }
        row.into_any_element()
    }
    fn options_panel(&self, cx: &Context<Self>) -> Div {
        let mut body = div()
            .id("options-body")
            .track_scroll(&self.dialog.scroll)
            .flex_1()
            .min_h_0()
            .overflow_y_scroll()
            .px(px(16.))
            .py(px(12.))
            .bg(rgb(BG));
        for &(title, ids) in GROUPS {
            let mut set = div()
                .relative()
                .mt(px(8.))
                .mb(px(19.))
                .pt(px(16.))
                .px(px(12.))
                .pb(px(10.))
                .border_1()
                .border_color(rgb(BORDER))
                .bg(rgb(PANEL))
                .child(
                    div()
                        .absolute()
                        .top(px(-10.))
                        .left(px(12.))
                        .px(px(5.))
                        .bg(rgb(BG))
                        .font_weight(FontWeight::SEMIBOLD)
                        .child(if title == "资源导出" {
                            "导出"
                        } else {
                            title
                        }),
                );
            for &id in ids {
                if self.dialog.state["fields"][id].is_null() {
                    continue;
                }
                if id == "tobmp" {
                    set = set.child(div().flex().children(
                        ["tobmp", "topng", "tojpg", "totga"].map(|id| self.option_row(id, cx)),
                    ));
                } else if !matches!(id, "topng" | "tojpg" | "totga") {
                    set = set.child(self.option_row(id, cx));
                }
            }
            if title == "纹理映射" {
                set = set.child(
                    div().flex().gap(px(7.)).children(
                        [
                            ("optionsAddTexture", "添加"),
                            ("optionsRemoveTexture", "移除"),
                        ]
                        .map(|(id, l)| {
                            self.button(
                                id,
                                l,
                                false,
                                move |s, _, _| s.send(json!({"type":id,"view":"export-options"})),
                                cx,
                            )
                        }),
                    ),
                );
            }
            body = body.child(set);
        }
        div()
            .flex_1()
            .min_h_0()
            .flex()
            .flex_col()
            .child(self.scrolling("options-scroll", body, &self.dialog.scroll, cx))
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(7.))
                    .px(px(16.))
                    .py(px(9.))
                    .border_t_1()
                    .border_color(rgb(BORDER))
                    .child(self.button(
                        "optionsReset",
                        "恢复默认",
                        false,
                        |s, _, _| s.send(json!({"type":"optionsReset","view":"export-options"})),
                        cx,
                    ))
                    .child(div().flex_1())
                    .children([("optionsSave", "确定"), ("optionsCancel", "取消")].map(
                        |(id, l)| {
                            self.button(
                                id,
                                l,
                                id == "optionsSave",
                                move |s, _, _| s.send(json!({"type":id,"view":"export-options"})),
                                cx,
                            )
                            .min_w(px(64.))
                            .text_center()
                        },
                    )),
            )
    }
    pub(super) fn field_popup(&self, window: &Window, cx: &Context<Self>) -> Div {
        let f = self.dialog.field.as_ref().unwrap();
        let h = f32::from(window.viewport_size().height);
        let w = f32::from(window.viewport_size().width);
        let p = self.dialog.field_position;
        let width = self.dialog.field_width.min(w);
        let height = (f.options.len() as f32 * 26. + 8. + if f.kind == "text" { 64. } else { 0. })
            .clamp(35., 280.)
            .min(h);
        div()
            .absolute()
            .inset_0()
            .occlude()
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(|s, _, _, cx| {
                    s.dialog.field = None;
                    cx.notify();
                }),
            )
            .child(
                div()
                    .id("field-choices")
                    .absolute()
                    .left(px(f32::from(p.x).min((w - width).max(0.))))
                    .top(px((f32::from(p.y)).min((h - height).max(0.))))
                    .w(px(width))
                    .max_h(px(height))
                    .overflow_y_scroll()
                    .bg(rgb(INPUT))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .shadow_lg()
                    .p(px(3.))
                    .on_mouse_down(MouseButton::Left, |_, _, cx| cx.stop_propagation())
                    .when(f.kind == "text", |d| d.child(self.dialog.input.clone()))
                    .children(f.options.iter().enumerate().map(|(i, v)| {
                        let text = string(v).to_owned();
                        div()
                            .id(("choice", i))
                            .px(px(7.))
                            .py(px(4.))
                            .hover(|d| d.bg(rgb(SELECTED)))
                            .child(text.clone())
                            .on_click(
                                cx.listener(move |s, _, _, cx| s.apply_field(&text, Some(i), cx)),
                            )
                    })),
            )
    }
    fn map_command(
        &self,
        id: &'static str,
        label: &'static str,
        glyph: Option<&'static str>,
        primary: bool,
        enabled: bool,
        cx: &Context<Self>,
    ) -> Stateful<Div> {
        div()
            .id(id)
            .flex()
            .justify_center()
            .items_center()
            .gap(px(7.))
            .px(px(11.))
            .py(px(5.))
            .min_h(px(32.))
            .whitespace_nowrap()
            .border_1()
            .border_color(rgb(if primary { ACCENT } else { BORDER }))
            .rounded(px(5.))
            .bg(rgb(if primary { ACCENT } else { PANEL }))
            .text_color(rgb(if primary { TITLE } else { TEXT }))
            .when_some(glyph, |d, g| {
                d.child(icon(g, 16., if primary { TITLE } else { TEXT }))
            })
            .child(label)
            .when_else(
                enabled,
                |d| {
                    d.hover(|d| d.border_color(rgb(MUTED)))
                        .cursor_pointer()
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.dialog.popover.clear();
                            s.send(json!({"type":"mapCommand","view":"map","id":id}));
                            cx.notify();
                        }))
                },
                |d| d.opacity(0.48),
            )
    }
    fn map_panel(&self, cx: &Context<Self>) -> Div {
        let p = &self.dialog.state;
        let q = &self.dialog.query;
        let busy = self.busy || p["busy"] == true;
        let blocked = busy || p["updating"] == true || self.dialog.search_timer.is_some();
        let count = number(&self.dialog.selection["count"]);
        let notice = p["queryError"]
            .as_str()
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| string(&p["notice"]))
            .to_owned();
        let root = div()
            .relative()
            .flex_1()
            .min_h_0()
            .line_height(px(18.85))
            .flex()
            .flex_col()
            .bg(rgb(BG));
        if p["main"].is_null() {
            return root.child(
                div()
                    .m(px(18.))
                    .flex_1()
                    .rounded(px(8.))
                    .border_1()
                    .border_dashed()
                    .border_color(rgb(BORDER))
                    .bg(rgb(PANEL))
                    .flex()
                    .flex_col()
                    .items_center()
                    .justify_center()
                    .gap(px(12.))
                    .child(icon("stack", 48., ACCENT))
                    .child(
                        div()
                            .text_size(px(24.))
                            .line_height(px(35.))
                            .font_weight(FontWeight::BOLD)
                            .child("打开资源映射"),
                    )
                    .child(
                        div()
                            .text_color(rgb(MUTED))
                            .child("浏览 AssetMap 中的资源，或打开两份映射比较版本差异。"),
                    )
                    .child(
                        div().mt(px(8.)).child(
                            self.map_command(
                                "openMain",
                                "选择映射文件",
                                Some("folder"),
                                true,
                                !busy,
                                cx,
                            )
                            .px(px(14.))
                            .py(px(7.)),
                        ),
                    )
                    .child(
                        div()
                            .text_size(px(12.))
                            .text_color(rgb(MUTED))
                            .child("可拖入一份或两份 .map 或 .json 文件"),
                    )
                    .when(!notice.is_empty(), |d| d.child(notice)),
            );
        }
        let files = div()
            .flex()
            .items_center()
            .gap(px(10.))
            .px(px(14.))
            .pt(px(12.))
            .pb(px(10.))
            .children(
                [
                    ("main", "主映射", "file", "openMain"),
                    ("other", "对比映射", "stack", "openOther"),
                ]
                .map(|(key, title, glyph, id)| {
                    let f = &p[key];
                    let vacant = f.is_null();
                    div()
                        .id(key)
                        .flex_1()
                        .min_w_0()
                        .flex()
                        .items_center()
                        .py(px(8.))
                        .px(px(10.))
                        .gap(px(9.))
                        .rounded(px(6.))
                        .border_1()
                        .border_color(rgb(BORDER))
                        .when_else(vacant, |d| d.border_dashed(), |d| d.bg(rgb(PANEL)))
                        .on_drop(cx.listener(move |s, paths: &ExternalPaths, _, cx| {
                            s.send(json!({"type":"mapPaths","paths":paths.paths(),"slot":key}));
                            cx.stop_propagation();
                        }))
                        .child(icon(glyph, 22., if vacant { MUTED } else { ACCENT }))
                        .child(
                            div()
                                .flex_1()
                                .min_w_0()
                                .child(div().text_size(px(12.)).text_color(rgb(ACCENT)).child(
                                    if vacant {
                                        title.into()
                                    } else {
                                        format!(
                                            "{title} · {} 条",
                                            chrome::grouped(number(&f["count"]))
                                        )
                                    },
                                ))
                                .child(
                                    div().truncate().child(
                                        if vacant {
                                            "添加一份映射以查看差异"
                                        } else {
                                            string(&f["name"])
                                        }
                                        .to_owned(),
                                    ),
                                ),
                        )
                        .child(
                            self.map_command(
                                id,
                                if vacant { "添加" } else { "更换" },
                                None,
                                false,
                                !busy,
                                cx,
                            )
                            .min_h(px(28.))
                            .py(px(3.)),
                        )
                        .when(key == "other" && !vacant, |d| {
                            d.child(
                                self.map_command("clearOther", "×", None, false, !busy, cx)
                                    .bg(rgba(0))
                                    .border_color(rgba(0))
                                    .text_size(px(19.))
                                    .text_color(rgb(MUTED)),
                            )
                        })
                }),
            )
            .child(self.button(
                "manage",
                "管理映射  ⌄",
                false,
                |s, _, cx| {
                    s.dialog.popover = if s.dialog.popover == "manage" {
                        "".into()
                    } else {
                        "manage".into()
                    };
                    cx.notify();
                },
                cx,
            ));
        let mut body = root.child(files);
        if !p["other"].is_null() {
            body = body.child(
                div().flex().mx(px(14.)).mb(px(8.)).gap(px(5.)).children(
                    ["主映射全部", "仅主映射", "仅对比映射", "内容不同"]
                        .into_iter()
                        .enumerate()
                        .map(|(i, l)| {
                            self.button(
                                ("compare", i),
                                l,
                                number(&p["compare"]) == i,
                                move |s, _, _| {
                                    if s.dialog.search_timer.is_some() {
                                        s.apply_map_query();
                                    }
                                    s.send(json!({"type":"mapCompare","view":"map","index":i}))
                                },
                                cx,
                            )
                            .flex()
                            .items_center()
                            .gap(px(7.))
                            .px(px(10.))
                            .min_h(px(30.))
                            .when(number(&p["compare"]) != i, |d| {
                                d.bg(rgba(0)).border_color(rgba(0)).text_color(rgb(MUTED))
                            })
                            .child(
                                div()
                                    .text_size(px(12.))
                                    .text_color(rgb(if number(&p["compare"]) == i {
                                        ACCENT
                                    } else {
                                        MUTED
                                    }))
                                    .child(chrome::grouped(number(&p["counts"][i]))),
                            )
                        }),
                ),
            );
        }
        let advanced_count = array(&q["fields"])
            .iter()
            .filter(|v| !string(v).trim().is_empty())
            .count()
            + usize::from(q["regex"] == true);
        let has = !string(&q["text"]).trim().is_empty()
            || !array(&q["types"]).is_empty()
            || advanced_count > 0;
        let type_count = array(&q["types"]).len();
        body=body.child(div().flex().items_center().gap(px(7.)).mx(px(14.)).mb(px(9.))
            .child(div().relative().flex_1().min_w_0().child(self.dialog.map_search.clone()).child(div().absolute().right(px(9.)).top(px(8.)).px(px(4.)).border_1().border_color(rgb(BORDER)).rounded(px(3.)).text_size(px(10.)).line_height(px(15.)).text_color(rgb(MUTED)).child("Ctrl+F")))
            .child(self.button("type-filter",if type_count>0{format!("资源类型 · {type_count}  ⌄")}else{"全部类型  ⌄".into()},false,|s,_,cx|{s.dialog.popover=if s.dialog.popover=="types"{"".into()}else{"types".into()};cx.notify();},cx))
            .child(self.button("advanced",if advanced_count>0 {format!("高级筛选 · {advanced_count}")}else{"高级筛选".into()},self.dialog.advanced,|s,_,cx|{s.dialog.advanced = !s.dialog.advanced;cx.notify();},cx).min_h(px(32.)))
            .when(has,|d|d.child(self.button("clear-filter","清除筛选",false,|s,w,cx|{
                s.dialog.query=json!({"text":"","fields":["","","","",""],"types":[],"regex":false});
                s.sync_map_inputs(cx);s.apply_map_query();w.focus(&s.dialog.map_search.read(cx).focus.clone(),cx);cx.notify();
            },cx))));
        if self.dialog.advanced {
            body = body.child(
                div()
                    .when_else(
                        self.dialog.map_narrow,
                        |d| d.grid().grid_cols(3),
                        |d| d.flex(),
                    )
                    .items_end()
                    .gap(px(8.))
                    .mx(px(14.))
                    .mb(px(9.))
                    .p(px(8.))
                    .bg(rgb(PANEL))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .rounded(px(6.))
                    .children(
                        ["名称", "容器路径", "源文件", "路径 ID", "资源哈希"]
                            .into_iter()
                            .enumerate()
                            .map(|(i, l)| {
                                div()
                                    .flex_1()
                                    .min_w_0()
                                    .text_size(px(12.))
                                    .child(l)
                                    .child(self.dialog.map_fields[i].clone())
                            }),
                    )
                    .child(
                        div()
                            .id("regex")
                            .flex()
                            .min_h(px(29.))
                            .items_center()
                            .gap(px(6.))
                            .px(px(3.))
                            .cursor_pointer()
                            .child(ui::checkbox(q["regex"] == true))
                            .child("使用正则表达式")
                            .on_click(cx.listener(|s, _, _, _| {
                                s.filter_map("regex", json!(s.dialog.query["regex"] != true))
                            })),
                    ),
            );
        }
        let detail = &self.dialog.selection["detail"];
        let mut side = div()
            .id("map-detail")
            .min_h_0()
            .flex()
            .flex_col()
            .bg(rgb(PANEL))
            .child(
                bar(31., PANEL)
                    .px(px(12.))
                    .gap(px(9.))
                    .border_b_1()
                    .border_color(rgb(BORDER))
                    .child(icon("browser", 16., ACCENT))
                    .child("条目详情"),
            );
        if detail.is_object() {
            let data = div()
                .id("detail-values")
                .flex_1()
                .min_h_0()
                .overflow_y_scroll()
                .p(px(12.))
                .child(
                    div()
                        .text_size(px(15.))
                        .font_weight(FontWeight::BOLD)
                        .child(string(&detail["cells"][0]).to_owned()),
                )
                .child(
                    div()
                        .flex()
                        .items_center()
                        .gap(px(8.))
                        .mt(px(5.))
                        .text_size(px(12.))
                        .text_color(rgb(ACCENT))
                        .child(asset_icon(string(&detail["cells"][4])))
                        .child(string(&detail["typeLabel"]).to_owned()),
                );
            let mut fields = div().mt(px(12.)).when(self.dialog.map_narrow, |d| {
                d.grid().grid_cols(2).gap_x(px(14.))
            });
            for (i, label, compare) in [
                (1, "容器路径", false),
                (2, "源文件", false),
                (3, "路径 ID", false),
                (5, "资源哈希", false),
                (5, "资源哈希（对比映射）", true),
                (2, "源文件（对比映射）", true),
            ] {
                let value = if compare {
                    string(&detail["compared"][if i == 2 { "source" } else { "hash" }])
                } else {
                    string(&detail["cells"][i])
                };
                if compare
                    && (detail["compared"].is_null()
                        || i == 2 && (value.is_empty() || value == string(&detail["cells"][2])))
                {
                    continue;
                }
                let label = if !compare
                    && detail["compared"].is_object()
                    && (i == 5 || i == 2 && detail["compared"]["source"] != detail["cells"][2])
                {
                    format!("{label}（主映射）")
                } else {
                    label.to_owned()
                };
                fields=fields.child(div().min_w_0().py(px(8.)).border_t_1().border_color(rgb(BORDER)).child(div().mb(px(4.)).text_size(px(11.)).text_color(rgb(if compare&&i==5{ACCENT}else{MUTED})).child(label))
                .child(div().flex().gap(px(4.)).text_size(px(12.)).child(div().flex_1().min_w_0().child(if value.is_empty() {"—"}else{value}.to_owned())).when(!value.is_empty(),|d|d.child(self.button(SharedString::from(format!("copy-{i}-{compare}")),"复制",false,move|s,_,_|s.send(json!({"type":"mapCopyField","view":"map","column":i,"compare":compare})),cx).px(px(4.)).py_0().min_h(px(21.)).bg(rgba(0)).border_color(rgba(0)).text_color(rgb(ACCENT)).text_size(px(11.))))));
            }
            side = side.child(data.child(fields));
        } else {
            side = side.child(note(if count > 1 {
                "选中单条资源可查看其完整信息。"
            } else {
                "选中条目可查看完整路径、路径 ID 和哈希。"
            }));
        }
        let narrow = self.dialog.map_narrow;
        body = body
            .child(
                div()
                    .mx(px(14.))
                    .flex_1()
                    .min_h_0()
                    .flex()
                    .when(narrow, |d| d.flex_col())
                    .rounded(px(6.))
                    .overflow_hidden()
                    .border_1()
                    .border_color(rgb(BORDER))
                    .child(
                        div()
                            .flex_1()
                            .min_w_0()
                            .min_h_0()
                            .flex()
                            .flex_col()
                            .child(
                                bar(31., PANEL)
                                    .px(px(12.))
                                    .text_size(px(12.))
                                    .text_color(rgb(MUTED))
                                    .child(format!(
                                        "{} 条结果",
                                        chrome::grouped(number(&p["results"]))
                                    ))
                                    .when(blocked, |d| d.child("  正在筛选…")),
                            )
                            .child(self.sheet(3, self.dialog.map_width, cx)),
                    )
                    .when(!narrow || count > 0, |d| {
                        d.child(
                            side.when_else(
                                narrow,
                                |d| d.h(px(175.)).max_h(relative(0.4)),
                                |d| d.w(px(self.dialog.side_width)),
                            )
                            .border_l_1()
                            .border_color(rgb(BORDER)),
                        )
                    }),
            )
            .child(
                bar(54., BG)
                    .px(px(14.))
                    .gap(px(6.))
                    .child(
                        div()
                            .text_color(rgb(MUTED))
                            .child(format!("已选 {} 条", chrome::grouped(count))),
                    )
                    .child(
                        div()
                            .flex_1()
                            .text_size(px(12.))
                            .text_color(rgb(ACCENT))
                            .child(notice),
                    )
                    .child(self.map_command(
                        "copySelection",
                        "复制所选",
                        None,
                        false,
                        !blocked && count > 0,
                        cx,
                    ))
                    .child(self.map_command(
                        "exportSelected",
                        "导出所选",
                        Some("export"),
                        false,
                        !blocked && count > 0,
                        cx,
                    ))
                    .child(self.map_command(
                        "loadSelected",
                        "加载到工作台",
                        None,
                        true,
                        !blocked && count > 0,
                        cx,
                    )),
            );
        if !self.dialog.popover.is_empty() {
            let manage = self.dialog.popover == "manage";
            let top = if manage {
                56.
            } else if p["other"].is_null() {
                104.
            } else {
                142.
            };
            let mut pop = div()
                .id("map-pop")
                .absolute()
                .top(px(top))
                .right(px(if manage { 14. } else { 100. }))
                .max_h(px(300.))
                .min_w(px(160.))
                .overflow_y_scroll()
                .p(px(6.))
                .bg(rgb(PANEL))
                .border_1()
                .border_color(rgb(BORDER))
                .rounded(px(6.))
                .shadow_lg()
                .on_mouse_down(MouseButton::Left, |_, _, cx| cx.stop_propagation());
            if manage {
                pop = pop
                    .child(self.map_command(
                        "relocateSource",
                        "重新定位当前结果的源文件",
                        None,
                        false,
                        !blocked,
                        cx,
                    ))
                    .child(self.map_command("clearMain", "关闭全部映射", None, false, true, cx));
            } else {
                pop = pop
                    .child(self.button(
                        "all-types",
                        "全部类型",
                        type_count == 0,
                        |s, _, _| s.filter_map("types", json!([])),
                        cx,
                    ))
                    .children(array(&p["types"]).iter().enumerate().map(|(i, t)| {
                        let types = array(&q["types"]).to_vec();
                        let id = t["id"].clone();
                        let active = types.contains(&id);
                        div()
                            .id(("type", i))
                            .flex()
                            .items_center()
                            .gap(px(8.))
                            .px(px(9.))
                            .py(px(5.))
                            .hover(|d| d.bg(rgb(HOVER)))
                            .cursor_pointer()
                            .child(ui::checkbox(active))
                            .child(string(&t["label"]).to_owned())
                            .on_click(cx.listener(move |s, _, _, _| {
                                let mut v = types.clone();
                                if active {
                                    v.retain(|x| x != &id);
                                } else {
                                    v.push(id.clone());
                                }
                                s.filter_map("types", json!(v));
                            }))
                            .w_full()
                    }));
            }
            body = body.child(
                div()
                    .absolute()
                    .inset_0()
                    .occlude()
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, _, _, cx| {
                            s.dialog.popover.clear();
                            cx.notify();
                        }),
                    )
                    .child(
                        pop.with_animation("map-pop-open", entrance(120), move |d, t| {
                            d.opacity(t).top(px(top - 3. * (1. - t)))
                        }),
                    ),
            );
        }
        body
    }
}
