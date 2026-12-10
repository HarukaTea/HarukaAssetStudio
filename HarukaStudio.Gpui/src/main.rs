#![windows_subsystem = "windows"]

mod backend;
mod bindata;
mod chrome;
mod dialogs;
mod mesh;
mod preview;
mod scrollbar;
mod search;
mod ui;
use chrome::Resize;
use ui::*;

use gpui::{prelude::*, *};
use search::Search;
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    sync::{Arc, mpsc::Sender},
};

const VIEWS: [&str; 4] = ["scene", "assets", "classes", "map"];
const PAGE: usize = 128;

fn string(v: &Value) -> &str {
    v.as_str().unwrap_or_default()
}
fn number(v: &Value) -> usize {
    v.as_u64().unwrap_or_default() as usize
}
fn array(v: &Value) -> &[Value] {
    v.as_array().map(Vec::as_slice).unwrap_or_default()
}

#[derive(Default)]
struct Table {
    revision: usize,
    count: usize,
    current: Option<usize>,
    rows: HashMap<usize, Value>,
    requested: HashSet<usize>,
    columns: Vec<(String, f32)>,
    fixed_columns: HashSet<usize>,
    sort: Option<usize>,
    reverse: bool,
    horizontal: ScrollHandle,
    scroll: UniformListScrollHandle,
}

impl Table {
    fn invalidate(&mut self) {
        self.rows.clear();
        self.requested.clear();
    }
}

#[derive(Default)]
struct Preview {
    meta: Value,
    image: Option<Arc<Image>>,

    mesh: Option<Entity<mesh::MeshView>>,
    bin: Option<Entity<bindata::BinData>>,
    lines: Vec<String>,
    widest: Option<usize>,
    selection: ((usize, usize), (usize, usize)),
    text_scroll: UniformListScrollHandle,
}

impl Preview {
    fn from_packet(
        meta: Value,
        bytes: Vec<u8>,
        commands: Option<Sender<Value>>,
        cx: &mut Context<Studio>,
    ) -> Self {
        let mut result = Self {
            meta,
            ..Self::default()
        };
        match string(&result.meta["mode"]) {
            "image" | "font" => {
                result.image = Some(Arc::new(Image::from_bytes(ImageFormat::Png, bytes)))
            }
            "model" => result.mesh = Some(cx.new(|cx| mesh::MeshView::new(bytes, cx))),
            "text" | "class" | "dump" => {
                result.lines = String::from_utf8_lossy(&bytes)
                    .lines()
                    .map(str::to_owned)
                    .collect();
                result.widest = result
                    .lines
                    .iter()
                    .enumerate()
                    .max_by_key(|(_, l)| l.len())
                    .map(|(i, _)| i);
            }
            "bindata" => {
                if let (Ok(doc), Some(sender)) = (serde_json::from_slice::<Value>(&bytes), commands)
                {
                    let revision = number(&result.meta["revision"]);
                    result.bin =
                        Some(cx.new(|cx| bindata::BinData::new(doc, revision, sender, cx)));
                }
            }
            _ => {}
        }
        result
    }
}

#[derive(Clone, Copy)]
struct AudioDrag {
    action: &'static str,
    revision: usize,
    max: usize,
    bounds: Bounds<Pixels>,
    value: usize,
}
struct Studio {
    focus: FocusHandle,
    context_menu: Value,
    explorer_width: f32,
    resizing: Option<Resize>,
    properties_height: f32,
    prop_filter: Entity<Search>,
    floor_image: Option<((u32, u32), Arc<RenderImage>)>,
    scene_search: Entity<Search>,
    folded: [bool; 2],
    property_scroll: ScrollHandle,
    scroll_drag: Option<scrollbar::Drag>,
    audio_drag: Option<AudioDrag>,
    menu_left: f32,
    menu_index: usize,
    root_index: usize,
    key_area: Option<&'static str>,
    title: Option<String>,
    commands: Option<Sender<Value>>,
    status: String,
    busy: bool,
    progress: usize,
    tables: [Table; 4],
    dialog: dialogs::Panels,
    tab: usize,
    inspector: Value,
    previews: [Preview; 2],
    preview_tab: usize,

    search: Entity<Search>,
    menus: Value,
    menu_inputs: HashMap<String, Entity<Search>>,
    menu_path: Vec<String>,
}

impl Studio {
    fn new(owner: isize, cx: &mut Context<Self>) -> Self {
        let search = cx.new(|cx| Search::labeled("搜索资源", true, cx));
        let scene_search = cx.new(|cx| Search::labeled("搜索场景层级", true, cx));
        cx.subscribe(&scene_search, |s,_,v:&search::Submit,_| s.send(json!({"view":"scene","type":"treeSearch","revision":s.tables[0].revision,"query":v.0,"shift":v.1.shift,"control":v.1.control,"alt":v.1.alt}))).detach();
        let prop_filter = cx.new(|cx| Search::labeled("筛选属性", true, cx));
        cx.observe(&prop_filter, |_, _, cx| cx.notify()).detach();
        cx.subscribe(&search, |this, _, event: &search::Submit, _| {
            this.find(&event.0)
        })
        .detach();
        let mut studio = Self {
            focus: cx.focus_handle(),
            context_menu: Value::Null,
            explorer_width: 355.,
            properties_height: 250.,
            floor_image: None,
            prop_filter,
            scene_search,
            folded: [false; 2],
            property_scroll: Default::default(),
            scroll_drag: None,
            audio_drag: None,
            menu_left: 6.,
            menu_index: 0,
            root_index: 0,
            key_area: None,
            resizing: None,
            title: None,
            commands: None,
            status: "正在连接资源后端…".into(),
            busy: false,
            progress: 0,
            tables: Default::default(),
            dialog: dialogs::Panels::new(cx),
            tab: 1,
            inspector: Value::Null,
            previews: Default::default(),
            preview_tab: 0,

            search,
            menus: Value::Null,
            menu_inputs: HashMap::new(),
            menu_path: vec![],
        };
        match backend::connect(owner) {
            Ok((send, receive)) => {
                studio.commands = Some(send);
                cx.spawn(async move |entity, cx| {
                    while let Ok(packet) = receive.recv().await {
                        if entity
                            .update(cx, |this, cx| this.receive(packet, cx))
                            .is_err()
                        {
                            break;
                        }
                    }
                })
                .detach();
            }
            Err(error) => studio.status = format!("无法启动资源后端：{error}"),
        }
        studio
    }

    fn send(&self, command: Value) {
        if let Some(tx) = &self.commands {
            let _ = tx.send(command);
        }
    }

    fn receive(&mut self, packet: backend::Packet, cx: &mut Context<Self>) {
        let p = packet.payload;
        if self.panel_event(&p, cx) {
            cx.notify();
            return;
        }
        let index = VIEWS.iter().position(|v| *v == packet.view);
        match string(&p["type"]) {
            "quit" => {
                cx.quit();
                return;
            }
            "disconnected" => {
                self.status = string(&p["text"]).into();
                self.commands = None;
                self.busy = false;
            }
            "status" => {
                self.status = string(&p["text"]).into();
                self.busy = p["busy"] == true;
                self.progress = number(&p["progress"]);
            }
            "context" => self.context_menu = p,
            "title" => self.title = Some(string(&p["text"]).into()),
            "menus" => {
                self.menus = p["menus"].clone();
                for id in ["cabName", "bothName", "unityVersion"] {
                    let Some((item, _)) = chrome::command(array(&self.menus), id, true) else {
                        continue;
                    };
                    let value = string(&item["value"]).to_owned();
                    if !self.menu_inputs.contains_key(id) {
                        let input = cx.new(Search::new);
                        cx.subscribe(&input, move |s, _, v: &search::Edited, _| {
                            s.send(json!({"type":"invokeMenu","id":id,"value":v.0}))
                        })
                        .detach();
                        cx.subscribe(&input, |s, _, _: &search::Submit, cx| {
                            s.menu_path.clear();
                            cx.notify();
                        })
                        .detach();
                        input.update(cx, |s, cx| s.reset(value, cx));
                        self.menu_inputs.insert(id.into(), input);
                    } else if self.menu_path.is_empty() {
                        self.menu_inputs[id].update(cx, |s, cx| s.reset(value, cx));
                    }
                }
            }
            "chrome" => {
                self.tab = number(&p["resourceTab"]).min(2);
                self.preview_tab = number(&p["previewTab"]).min(1);
            }
            "assetList" | "treeState" => {
                if let Some(i) = index {
                    let t = &mut self.tables[i];
                    let revision = number(&p["revision"]);
                    if t.revision != revision {
                        t.scroll.scroll_to_item(0, ScrollStrategy::Top);
                        t.revision = revision;
                        t.current = None;
                    }
                    t.count = number(&p["count"]);
                    if let Some(cols) = p["columns"].as_array()
                        && cols.len() != t.columns.len()
                    {
                        t.columns = cols
                            .iter()
                            .map(|c| {
                                (
                                    string(&c["name"]).to_owned(),
                                    number(&c["width"]).max(50) as f32,
                                )
                            })
                            .collect();
                    }
                    t.sort = p["sort"].as_u64().map(|n| n as usize);
                    t.reverse = p["reverse"] == true;
                    t.invalidate();
                    if let Some(row) = p["reveal"].as_u64() {
                        t.scroll
                            .scroll_to_item(row as usize, ScrollStrategy::Center);
                    }
                    if i == 1 {
                        self.search
                            .update(cx, |s, cx| s.reset(string(&p["search"]).into(), cx));
                    }
                }
            }
            "assetSelectionChanged" => {
                if let Some(i) = index {
                    self.tables[i].invalidate();
                }
            }
            "assetRows" | "treeRows" => {
                if let Some(i) = index {
                    let t = &mut self.tables[i];
                    let start = number(&p["start"]);
                    if t.revision != number(&p["revision"])
                        || !t.requested.contains(&(start / PAGE))
                    {
                        return;
                    }
                    for (ix, row) in array(&p["rows"]).iter().enumerate() {
                        t.rows.insert(start + ix, row.clone());
                    }
                }
            }
            "modelKey" => {
                if let Some(m) = &self.previews[0].mesh {
                    m.update(cx, |s, cx| {
                        s.key(
                            &(number(&p["key"]) as u8 as char)
                                .to_ascii_lowercase()
                                .to_string(),
                            cx,
                        )
                    });
                }
            }
            "properties" => {
                self.inspector = p;
                self.tables[1].invalidate();
            }
            "preview" => {
                let i = usize::from(packet.view == "dump");
                self.previews[i] = Preview::from_packet(p, packet.bytes, self.commands.clone(), cx);
            }
            "avatarSkills" | "nativePromotions" | "nativeAvatarText" => {
                if let Some(bin) = &self.previews[0].bin {
                    bin.update(cx, |s, cx| s.receive(p, cx));
                }
            }
            "audioState" if self.previews[0].meta["revision"] == p["revision"] => {
                self.previews[0].meta["audio"] = p["audio"].clone();
            }
            _ => return,
        }
        cx.notify();
    }

    fn find(&self, text: &str) {
        let rev = self.tables[self.tab].revision;
        if self.tab == 1 {
            self.send(json!({"view":"assets","type":"assetQuery","revision":rev,"text":text}));
            self.send(json!({"view":"assets","type":"assetSearch","revision":rev}));
        } else if self.tab == 0 {
            self.send(json!({"view":"scene","type":"treeSearch","revision":rev,"query":text}));
        }
    }

    fn pick(&self, directories: bool, export: bool, cx: &mut Context<Self>) {
        if self.busy || self.commands.is_none() {
            return;
        }
        let revision = self.tables[1].revision;
        let selection_revision = number(&self.inspector["selectionRevision"]);
        let picker = cx.prompt_for_paths(PathPromptOptions {
            files: !directories,
            directories,
            multiple: !directories,
            prompt: Some(
                if export {
                    "选择导出文件夹"
                } else if directories {
                    "加载文件夹"
                } else {
                    "加载文件"
                }
                .into(),
            ),
        });
        cx.spawn(async move |entity, cx| {
            let result = picker.await;
            let _ = entity.update(cx, |this, cx| match result {
                Ok(Ok(Some(paths))) if !paths.is_empty() => {
                    this.send(if export {
                        json!({"type":"exportTo","directory":paths[0],"revision":revision,"selectionRevision":selection_revision})
                    } else {
                        json!({"type":"loadPaths","paths":paths})
                    });
                }
                Ok(Err(e)) => {
                    this.status = e.to_string();
                    cx.notify();
                }
                _ => {}
            });
        })
        .detach();
    }

    fn button(
        &self,
        id: impl Into<ElementId>,
        label: impl Into<SharedString>,
        active: bool,
        click: impl Fn(&mut Self, &mut Window, &mut Context<Self>) + 'static,
        cx: &Context<Self>,
    ) -> Stateful<Div> {
        div()
            .id(id)
            .px_3()
            .py_1()
            .rounded_sm()
            .cursor_pointer()
            .whitespace_nowrap()
            .bg(rgb(if active { SELECTED } else { RAISED }))
            .border_1()
            .border_color(rgb(if active { ACCENT } else { BORDER }))
            .hover(|s| s.bg(rgb(HOVER)))
            .child(label.into())
            .on_click(cx.listener(move |s, _, w, cx| click(s, w, cx)))
    }

    fn row(
        &self,
        tab: usize,
        index: usize,
        data: Option<&Value>,
        cx: &Context<Self>,
    ) -> Stateful<Div> {
        let empty = Value::Null;
        let data = data.unwrap_or(&empty);
        let revision = self.tables[tab].revision;
        let map = tab == 3;
        let row=div().id(("row",index)).w_full().h(px(if map{32.}else{23.})).whitespace_nowrap().flex().items_center().overflow_hidden()
            .bg(rgb(if data["selected"]==true {SELECTED}else if matches!(tab,1|3)&&index.is_multiple_of(2){STRIPE}else if matches!(tab,1|3){BG}else{PANEL})).when(data["selected"]!=true,|d|d.hover(|d|d.bg(rgb(HOVER))))
            .on_click(cx.listener(move|s,e:&ClickEvent,w,cx|{w.focus(&s.focus,cx);s.key_area=None;s.tables[tab].current=Some(index);
                s.send(json!({"view":VIEWS[tab],"type":if matches!(tab,1|3){"assetSelect"}else{"treeSelect"},"index":index,"revision":revision,"toggle":e.modifiers().control,"extend":e.modifiers().shift}));}));
        if matches!(tab, 1 | 3) {
            let columns = if map {
                vec![0, 4, 1, 2, 3]
            } else {
                (0..self.tables[tab].columns.len()).collect()
            };
            return row.children(columns.into_iter().map(|i|{
                let cells=&data["cells"];
                let full=if i==if map{4}else{2}{data["typeLabel"].as_str().unwrap_or_else(||string(&cells[i]))}else{string(&cells[i])};
                let text=if map&&i==2{full.rsplit(['/',char::from(92)]).next().unwrap_or(full)}else if map&&i==0&&full.is_empty(){"未命名资源"}else{full};
                let help=full.to_owned();let selected=data["selected"]==true;
                let width=if map { self.dialog.map_columns[i] } else { self.tables[tab].columns[i].1 };
                div().id(("cell",i)).tooltip(move|_,cx|tip(&help,cx)).w(px(width)).flex_none().h_full().flex().items_center().px(px(if map{12.}else{8.})).gap(px(7.))
                .when(map&&i==0,|d|d.child(div().id("row-check").child(ui::checkbox(selected)).on_click(cx.listener(move|s,_,_,cx|{
                    s.send(json!({"view":"map","type":"assetSelect","index":index,"revision":revision,"toggle":true}));cx.stop_propagation();}))))
                .when(i==0,|d|d.child(asset_icon(string(&cells[if map{4}else{2}])))).child(div().min_w_0().truncate().child(text.to_owned()))
                .on_mouse_down(MouseButton::Right,cx.listener(move|s,e:&MouseDownEvent,w,cx|{w.focus(&s.focus,cx);if map {if !selected{s.send(json!({"type":"assetSelect","view":"map","revision":revision,"index":index}));}}else{s.send(json!({"type":"assetContext","view":"assets","revision":revision,"index":index,"column":i,"x":f32::from(e.position.x),"y":f32::from(e.position.y)}));}}))
            }));
        }
        if tab == 0 {
            let action = |kind: &'static str| {
                cx.listener(move |s: &mut Studio, _: &ClickEvent, _, cx| {
                    s.send(json!({"type":kind,"view":"scene","revision":revision,"index":index}));
                    cx.stop_propagation();
                })
            };
            row.pl(px(number(&data["depth"]) as f32 * 16.))
                .gap(px(5.))
                .child(
                    div()
                        .id("twisty")
                        .w(px(18.))
                        .flex_none()
                        .text_center()
                        .child(if data["branch"] != true {
                            ""
                        } else if data["expanded"] == true {
                            "▾"
                        } else {
                            "▸"
                        })
                        .when(data["branch"] == true, |d| d.on_click(action("treeExpand"))),
                )
                .child(
                    ui::checkbox(data["checked"] == true)
                        .size(px(12.))
                        .id("node-check")
                        .on_click(action("treeCheck")),
                )
                .child(asset_icon(if number(&data["depth"]) == 0 {
                    "Folder"
                } else {
                    "GameObject"
                }))
                .child(
                    div()
                        .truncate()
                        .when(data["model"] == true, |d| d.text_color(rgb(ACCENT)))
                        .child(string(&data["text"]).to_owned()),
                )
        } else {
            row.px(px(8.))
                .gap(px(5.))
                .child(
                    div().w(px(44.)).child(
                        data["classId"]
                            .as_str()
                            .map(str::to_owned)
                            .unwrap_or_else(|| data["classId"].to_string()),
                    ),
                )
                .child(
                    div()
                        .flex_1()
                        .truncate()
                        .child(string(&data["text"]).to_owned()),
                )
                .child(
                    div()
                        .w(relative(0.25))
                        .child(string(&data["version"]).to_owned()),
                )
        }
    }

    fn table(&self, tab: usize, cx: &Context<Self>) -> impl IntoElement {
        uniform_list(VIEWS[tab], self.tables[tab].count, cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
            let t = &mut s.tables[tab];
            let first = range.start / PAGE;
            let last = range.end.saturating_sub(1) / PAGE;
            t.requested.retain(|page| *page + 2 >= first && *page <= last + 2);
            t.rows.retain(|i,_| t.requested.contains(&(*i/PAGE)));
            for page in first..=last {
                if t.requested.insert(page) && page * PAGE < t.count && let Some(tx) = &s.commands {
                    let _ = tx.send(json!({"type":if tab==1 || tab==3 {"assetRows"} else {"treeRows"},"view":VIEWS[tab],
                        "start":page*PAGE,"length":PAGE,"revision":t.revision}));
                }
            }
            range.map(|i| s.row(tab,i,s.tables[tab].rows.get(&i),cx)).collect()
        })).track_scroll(&self.tables[tab].scroll).w_full().flex_1().min_h_0()
    }

    fn invoke(&mut self, item: &Value, cx: &mut Context<Self>) {
        let id = string(&item["id"]);
        if item["enabled"] == false {
            return;
        }
        match string(&item["kind"]) {
            "menu" => {
                if self.menu_path.last().map(String::as_str) == Some(id) {
                    self.menu_path.pop();
                } else {
                    self.menu_path.push(id.into());
                    self.send(json!({"type":"openMenu","id":id}));
                }
            }
            _ => {
                self.menu_path.clear();
                match id {
                    "loadFileToolStripMenuItem" => self.pick(false, false, cx),
                    "loadFolderToolStripMenuItem" => self.pick(true, false, cx),
                    "exportSelectedAssetsMenuItem" => self.pick(true, true, cx),
                    _ if item["kind"] == "text" || item["kind"] == "select" => {
                        self.edit_menu(item, cx)
                    }
                    _ => self.send(json!({"type":"invokeMenu","id":id})),
                }
            }
        }
        cx.notify();
    }

    fn keyboard(&mut self, e: &KeyDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        let key = e.keystroke.key.as_str();
        let mods = e.keystroke.modifiers;
        if key == "escape" {
            self.context_menu = Value::Null;
            self.menu_path.clear();
            if self.dialog.open() {
                if self.dialog.field_open() {
                    self.dialog.dismiss_field();
                } else if !self.dialog.popover.is_empty() {
                    self.dialog.popover.clear();
                } else {
                    self.send(json!({"type":"dialogClose"}));
                }
            }
            cx.notify();
            return;
        }
        if key == "f10" && !mods.shift && !self.dialog.open() {
            self.key_area = Some("menu");
            self.menu_path.clear();
            self.root_index = 0;
            w.focus(&self.focus, cx);
            cx.notify();
            return;
        }
        if self.dialog.name == "about" {
            self.dialog.about_license = match key {
                "left" | "right" => !self.dialog.about_license,
                "home" => false,
                "end" => true,
                _ => return,
            };
            self.dialog.scroll_to_top();
            cx.notify();
            return;
        }
        if !self.menu_path.is_empty() && !self.dialog.field_open() {
            let choices: Vec<_> = self
                .menu_items()
                .iter()
                .filter(|m| {
                    m["enabled"] != false && !matches!(string(&m["kind"]), "separator" | "heading")
                })
                .cloned()
                .collect();
            let n = choices.len();
            if n == 0 {
                return;
            }
            let index = self.menu_index.min(n - 1);
            match key {
                "up" => self.menu_index = (index + n - 1) % n,
                "down" => self.menu_index = (index + 1) % n,
                "home" => self.menu_index = 0,
                "end" => self.menu_index = n - 1,
                "left" => {
                    self.menu_path.pop();
                    self.menu_index = 0;
                }
                "right" if choices[index]["kind"] == "menu" => {
                    self.invoke(&choices[index], cx);
                    self.menu_index = 0;
                }
                "enter" | "space" => {
                    self.invoke(&choices[index], cx);
                    self.menu_index = 0;
                }
                _ => return,
            }
            cx.notify();
            return;
        }
        if self.key_area == Some("menu") && self.focus.is_focused(w) && !self.dialog.open() {
            let n = array(&self.menus).len();
            if n > 0 {
                match key {
                    "left" => self.root_index = (self.root_index + n - 1) % n,
                    "right" => self.root_index = (self.root_index + 1) % n,
                    "home" => self.root_index = 0,
                    "end" => self.root_index = n - 1,
                    "up" | "down" | "enter" | "space" => {
                        let i = self.root_index.min(n - 1);
                        self.menu_left = array(&self.menus)[..i]
                            .iter()
                            .map(|v| string(&v["label"]).chars().count() as f32 * 13. + 19.)
                            .sum::<f32>()
                            + 6.;
                        let item = self.menus[i].clone();
                        self.invoke(&item, cx);
                        self.menu_index = 0;
                    }
                    _ => {}
                }
            }
            if matches!(
                key,
                "up" | "down" | "left" | "right" | "home" | "end" | "enter" | "space"
            ) {
                cx.notify();
                return;
            }
        }
        if self.focus.is_focused(w)
            && !self.dialog.open()
            && let Some(area) = self.key_area
        {
            if matches!(area, "preview" | "resources")
                && !mods.control
                && matches!(key, "left" | "right" | "home" | "end")
            {
                let (index, n) = if area == "preview" {
                    (self.preview_tab, 2)
                } else {
                    (self.tab, 3)
                };
                let next = match key {
                    "left" => (index + n - 1) % n,
                    "right" => (index + 1) % n,
                    "home" => 0,
                    _ => n - 1,
                };
                self.send(json!({"type":"workspaceTab","pane":area,"index":next}));
                return;
            }
            if area == "explorer-resize" && matches!(key, "left" | "right") {
                self.explorer_width = (self.explorer_width
                    + if key == "left" { 16. } else { -16. })
                .clamp(235., (f32::from(w.viewport_size().width) - 230.).max(235.));
                cx.notify();
                return;
            }
            if area == "prop-resize" && matches!(key, "up" | "down") {
                self.properties_height = (self.properties_height
                    + if key == "up" { 16. } else { -16. })
                .clamp(96., (f32::from(w.viewport_size().height) - 246.).max(96.));
                cx.notify();
                return;
            }
        }
        if self.key_area == Some("text") && self.focus.is_focused(w) && !self.dialog.open() {
            let p = &mut self.previews[self.preview_tab];
            if mods.control && key == "a" {
                if let Some(last) = p.lines.last() {
                    p.selection = ((0, 0), (p.lines.len() - 1, last.len()));
                }
                cx.notify();
                return;
            }
            if mods.control && key == "c" {
                let (a, b) = p.selection;
                let (a, b) = (a.min(b), a.max(b));
                if a != b && b.0 < p.lines.len() {
                    let text = (a.0..=b.0)
                        .map(|i| {
                            let line = &p.lines[i];
                            &line[if i == a.0 { a.1 } else { 0 }..if i == b.0 {
                                b.1
                            } else {
                                line.len()
                            }]
                        })
                        .collect::<Vec<_>>()
                        .join("\r\n");
                    cx.write_to_clipboard(ClipboardItem::new_string(text));
                }
                return;
            }
        }
        let table = if self.dialog.name == "map" {
            3
        } else {
            self.tab
        };
        if mods.control && key == "f" {
            let input = if table == 3 {
                &self.dialog.map_search
            } else if table == 0 {
                &self.scene_search
            } else {
                &self.search
            };
            w.focus(&input.read(cx).focus.clone(), cx);
            return;
        }
        if mods.control && key == "o" && !self.dialog.open() {
            self.pick(false, false, cx);
            return;
        }
        if !self.focus.is_focused(w) || (self.dialog.open() && table != 3) {
            return;
        }
        if table == 3 && mods.control && matches!(key, "a" | "c") {
            self.send(json!({"view":"map","type":if key=="a"{"assetSelectAll"}else{"assetCopy"},"revision":self.tables[3].revision}));
            return;
        }
        if table != 3 && mods.control && matches!(key, "r" | "g" | "b" | "a" | "n" | "s" | "w") {
            if matches!(key, "w" | "n" | "s")
                && let Some(mesh) = &self.previews[0].mesh
            {
                mesh.update(cx, |s, cx| s.key(key, cx));
            } else {
                self.send(
                    json!({"type":"workspaceKey","key":key.to_ascii_uppercase().as_bytes()[0]}),
                );
            }
            return;
        }
        let t = &mut self.tables[table];
        if t.count == 0 {
            return;
        }
        let current = t.current.unwrap_or(0);
        let page = (f32::from(t.scroll.0.borrow().base_handle.bounds().size.height)
            / if table == 3 { 32. } else { 23. })
        .floor()
        .max(1.) as usize;
        if table == 0 && matches!(key, "left" | "right" | "space") {
            let row = t.rows.get(&current);
            let kind = match key {
                "space" => "treeCheck",
                "left" if row.is_some_and(|v| v["expanded"] == true) => "treeExpand",
                "left" => "treeParent",
                "right" if row.is_some_and(|v| v["branch"] == true && v["expanded"] != true) => {
                    "treeExpand"
                }
                _ => "",
            };
            if !kind.is_empty() {
                let revision = t.revision;
                self.send(json!({"type":kind,"view":"scene","revision":revision,"index":current}));
                return;
            }
        }
        if key == "contextmenu" || key == "f10" && mods.shift {
            if table == 1 {
                let rev = t.revision;
                let bounds = t.scroll.0.borrow().base_handle.bounds();
                self.send(json!({"type":"assetContext","view":"assets","column":0,"index":current,"revision":rev,"x":f32::from(bounds.left())+8.,"y":f32::from(bounds.top())+23.}));
            }
            return;
        }
        let to = match key {
            "home" => 0,
            "end" => t.count - 1,
            "down" => {
                if t.current.is_none() {
                    0
                } else {
                    current + 1
                }
            }
            "up" => current.saturating_sub(1),
            "right" if table == 0 => current + 1,
            "pagedown" => current + page,
            "pageup" => current.saturating_sub(page),
            "space" => current,
            _ => return,
        }
        .min(t.count - 1);
        t.current = Some(to);
        t.scroll.scroll_to_item(to, ScrollStrategy::Nearest);
        if mods.control && key != "space" && !mods.shift {
            cx.notify();
            return;
        }
        let revision = t.revision;
        self.send(json!({"view":VIEWS[table],"type":if table==1||table==3{"assetSelect"}else{"treeSelect"},
            "revision":revision,"index":to,"extend":mods.shift,"toggle":mods.control}));
        cx.notify();
    }
    fn context_overlay(&self, window: &Window, cx: &Context<Self>) -> Div {
        let size = window.viewport_size();
        let left = (self.context_menu["x"].as_f64().unwrap_or(0.) as f32)
            .min((f32::from(size.width) - 245.).max(4.))
            .max(4.);
        let top = (self.context_menu["y"].as_f64().unwrap_or(0.) as f32)
            .min(
                (f32::from(size.height)
                    - array(&self.context_menu["items"]).len() as f32 * 28.
                    - 12.)
                    .max(4.),
            )
            .max(4.);
        div()
            .absolute()
            .inset_0()
            .occlude()
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(|s, _, _, cx| {
                    s.context_menu = Value::Null;
                    cx.notify();
                }),
            )
            .child(
                div()
                    .absolute()
                    .top(px(top))
                    .w(px(240.))
                    .rounded(px(4.))
                    .shadow_lg()
                    .left(px(left))
                    .p_1()
                    .bg(rgb(PANEL))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .flex()
                    .flex_col()
                    .on_mouse_down(MouseButton::Left, |_, _, cx| cx.stop_propagation())
                    .children(array(&self.context_menu["items"]).iter().map(|m| {
                        let item = m.clone();
                        self.button(
                            SharedString::from(string(&m["id"]).to_owned()),
                            string(&m["label"]).to_owned(),
                            false,
                            move |s, _, cx| {
                                s.context_menu = Value::Null;
                                s.invoke(&item, cx);
                            },
                            cx,
                        )
                        .h(px(27.))
                        .bg(rgb(PANEL))
                        .border_0()
                        .when(m["enabled"] == false, |d| d.opacity(0.48))
                    }))
                    .with_animation("context-open", entrance(140), move |d, t| {
                        d.opacity(0.6 + 0.4 * t).top(px(top - 4. * (1. - t)))
                    }),
            )
    }
    fn audio_slider(
        &self,
        action: &'static str,
        label: &str,
        value: usize,
        max: usize,
        revision: usize,
        cx: &Context<Self>,
    ) -> Div {
        let bounds = std::rc::Rc::new(std::cell::Cell::new(Bounds::<Pixels>::default()));
        let layout = bounds.clone();
        let value = self
            .audio_drag
            .filter(|d| d.action == action && d.revision == revision)
            .map_or(value, |d| d.value);
        let fraction = (value as f32 / max.max(1) as f32).clamp(0., 1.);
        div()
            .flex()
            .items_center()
            .gap(px(4.))
            .when(!label.is_empty(), |d| d.child(label.to_owned()))
            .child(
                div()
                    .id(action)
                    .relative()
                    .flex_1()
                    .h(px(17.))
                    .flex()
                    .items_center()
                    .mx(px(6.))
                    .cursor_pointer()
                    .child(
                        div()
                            .h(px(4.))
                            .w_full()
                            .bg(rgb(BORDER))
                            .rounded(px(2.))
                            .child(div().h_full().w(relative(fraction)).bg(rgb(ACCENT))),
                    )
                    .child(
                        div()
                            .absolute()
                            .left(relative(fraction))
                            .ml(px(-6.))
                            .size(px(13.))
                            .rounded_full()
                            .bg(rgb(ACCENT)),
                    )
                    .child(
                        canvas(|_, _, _| (), move |b, _, _, _| layout.set(b))
                            .absolute()
                            .size_full(),
                    )
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                            s.audio_drag = Some(AudioDrag {
                                action,
                                revision,
                                max,
                                bounds: bounds.get(),
                                value,
                            });
                            s.move_audio(e.position.x, false);
                            cx.notify();
                        }),
                    ),
            )
    }
    fn move_audio(&mut self, x: Pixels, finish: bool) {
        let Some(mut drag) = self.audio_drag else {
            return;
        };
        let fraction = (f32::from(x - drag.bounds.left())
            / f32::from(drag.bounds.size.width).max(1.))
        .clamp(0., 1.);
        drag.value = (fraction * drag.max as f32).round() as usize;
        if self.previews[0].meta["revision"] == drag.revision as u64
            && (finish || drag.action == "volume")
        {
            self.send(json!({"type":"audioCommand","action":drag.action,"view":"preview","value":drag.value,"revision":drag.revision}));
        }
        self.audio_drag = if finish { None } else { Some(drag) };
    }
}

fn main() {
    gpui_platform::application()
        .with_assets(StudioIcons)
        .run(|cx| {
            if let Ok(backend) = backend::executable()
                && let Some(bin) = backend.parent()
                && let Ok(font) = std::fs::read(bin.join("fonts/DreamHanSansSC-W17.ttf"))
            {
                let _ = cx.text_system().add_fonts(vec![font.into()]);
            }
            cx.on_window_closed(|cx, _| {
                if cx.windows().is_empty() {
                    cx.quit();
                }
            })
            .detach();
            let restore = cx
                .primary_display()
                .map(|d| {
                    let area = d.visible_bounds().size;
                    size(area.width * 0.7, area.height * 0.7)
                })
                .unwrap_or(size(px(1100.), px(740.)));
            let bounds = Bounds::centered(None, restore, cx);
            cx.open_window(
                WindowOptions {
                    window_bounds: Some(WindowBounds::Maximized(bounds)),
                    window_min_size: Some(size(
                        restore.width.min(px(680.)),
                        restore.height.min(px(440.)),
                    )),
                    titlebar: Some(TitlebarOptions {
                        title: Some(concat!("HarukaStudio v", env!("HARUKA_VERSION")).into()),
                        ..Default::default()
                    }),
                    ..Default::default()
                },
                |window, cx| {
                    use raw_window_handle::{HasWindowHandle, RawWindowHandle};
                    let owner = match HasWindowHandle::window_handle(window).map(|h| h.as_raw()) {
                        Ok(RawWindowHandle::Win32(h)) => {
                            use windows::Win32::{Foundation::HWND, Graphics::Dwm::*};
                            let hwnd = HWND(h.hwnd.get() as *mut _);
                            // Match the original Windows caption, including when Windows uses a light theme.
                            for (attribute, value) in [
                                (DWMWA_USE_IMMERSIVE_DARK_MODE, 1u32),
                                (DWMWA_CAPTION_COLOR, 0x00211d1d),
                            ] {
                                unsafe {
                                    let _ = DwmSetWindowAttribute(
                                        hwnd,
                                        attribute,
                                        std::ptr::from_ref(&value).cast(),
                                        size_of_val(&value) as u32,
                                    );
                                }
                            }
                            h.hwnd.get()
                        }
                        _ => 0,
                    };
                    cx.new(|cx| {
                        let studio = Studio::new(owner, cx);
                        window.focus(&studio.focus, cx);
                        studio
                    })
                },
            )
            .detach_and_log_err(cx);
            cx.activate(true);
        });
}
