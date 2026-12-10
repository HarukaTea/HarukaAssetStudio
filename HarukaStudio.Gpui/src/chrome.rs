use super::*;

#[derive(Clone, Copy)]
pub(super) enum Resize {
    Explorer,
    Properties,
    Column {
        tab: usize,
        index: usize,
        start: f32,
        width: f32,
    },
}

pub(super) fn command<'a>(
    items: &'a [Value],
    id: &str,
    enabled: bool,
) -> Option<(&'a Value, bool)> {
    for item in items {
        let enabled = enabled && item["enabled"] != false;
        if item["id"] == id {
            return Some((item, enabled));
        }
        if let Some(result) = command(array(&item["children"]), id, enabled) {
            return Some(result);
        }
    }
    None
}

impl Studio {
    fn ribbon(&self, cx: &Context<Self>) -> Div {
        type Action = (&'static str, &'static str, &'static str);
        let groups: &[(&str, &[Action])] = &[
            (
                "加载",
                &[
                    ("loadFileToolStripMenuItem", "file", "文件"),
                    ("loadFolderToolStripMenuItem", "folder", "文件夹"),
                ],
            ),
            (
                "映射",
                &[("assetBrowserToolStripMenuItem", "browser", "映射浏览")],
            ),
            (
                "导出",
                &[
                    ("exportSelectedAssetsMenuItem", "export", "所选资源"),
                    ("exportAllAssetsMenuItem", "stack", "全部资源"),
                    ("showExpOpt", "settings", "选项"),
                ],
            ),
        ];
        bar(62., PANEL)
            .items_start()
            .px(px(2.))
            .pt(px(4.))
            .pb(px(3.))
            .border_b_1()
            .border_color(rgb(TABS))
            .children(groups.iter().enumerate().map(|(i, (title, actions))| {
                div()
                    .flex()
                    .h_full()
                    .flex_col()
                    .items_center()
                    .justify_between()
                    .px(px(8.))
                    .when(i > 0, |d| d.border_l_1().border_color(rgb(BORDER)))
                    .child(div().flex().gap(px(2.)).children(actions.iter().map(
                        |&(id, glyph, label)| {
                            let entry = command(array(&self.menus), id, true);
                            let active = entry.is_some_and(|(_, enabled)| enabled);
                            let help = entry
                                .map(|(item, _)| {
                                    item["title"]
                                        .as_str()
                                        .unwrap_or_else(|| string(&item["label"]))
                                })
                                .unwrap_or(label)
                                .to_owned();
                            let color = match glyph {
                                "folder" | "browser" => ACCENT,
                                "settings" => SECONDARY,
                                _ => TEXT,
                            };
                            div()
                                .id(id)
                                .tooltip(move |_, cx| tip(&help, cx))
                                .flex()
                                .flex_col()
                                .items_center()
                                .justify_center()
                                .gap(px(1.))
                                .min_w(px(48.))
                                .px(px(6.))
                                .pt(px(1.))
                                .pb(px(2.))
                                .rounded(px(4.))
                                .text_size(px(12.))
                                .line_height(px(16.))
                                .child(icon(glyph, 20., color))
                                .child(label)
                                .when(!active, |d| d.opacity(0.28))
                                .when(active, |d| {
                                    d.hover(|d| d.bg(rgb(HOVER))).cursor_pointer().on_click(
                                        cx.listener(move |s, _, _, cx| {
                                            if let Some((m, true)) =
                                                command(array(&s.menus), id, true)
                                            {
                                                let m = m.clone();
                                                s.invoke(&m, cx);
                                            }
                                        }),
                                    )
                                })
                        },
                    )))
                    .child(
                        div()
                            .text_size(px(10.5))
                            .line_height(px(13.))
                            .text_color(rgb(SECONDARY))
                            .child(*title),
                    )
            }))
    }

    fn menubar(&self, cx: &Context<Self>) -> Div {
        bar(28., TITLE)
            .px(px(6.))
            .gap(px(1.))
            .border_b_1()
            .border_color(rgb(TABS))
            .children(array(&self.menus).iter().enumerate().map(|(i, m)| {
                let item = m.clone();
                let hovered = m.clone();
                let id = string(&m["id"]).to_owned();
                let left = array(&self.menus)[..i]
                    .iter()
                    .map(|v| string(&v["label"]).chars().count() as f32 * 13. + 19.)
                    .sum::<f32>()
                    + 6.;
                div()
                    .id(("root-menu", i))
                    .flex()
                    .items_center()
                    .h(px(24.))
                    .px(px(9.))
                    .rounded(px(3.))
                    .when(
                        self.menu_path.first() == Some(&id)
                            || (self.key_area == Some("menu")
                                && self.root_index == i
                                && self.menu_path.is_empty()),
                        |d| d.bg(rgb(HOVER)),
                    )
                    .hover(|d| d.bg(rgb(HOVER)))
                    .child(string(&m["label"]).to_owned())
                    .on_click(cx.listener(move |s, _, w, cx| {
                        w.focus(&s.focus, cx);
                        s.key_area = Some("menu");
                        s.root_index = i;
                        s.menu_left = left;
                        s.menu_index = 0;
                        let close = s.menu_path.first() == Some(&id);
                        s.menu_path.clear();
                        if !close {
                            s.invoke(&item, cx);
                        }
                        cx.notify();
                    }))
                    .on_hover(cx.listener(move |s, on, _, cx| {
                        if *on
                            && !s.menu_path.is_empty()
                            && s.menu_path[0] != string(&hovered["id"])
                            && hovered["kind"] == "menu"
                        {
                            s.menu_path.clear();
                            s.menu_left = left;
                            s.menu_index = 0;
                            s.invoke(&hovered, cx);
                        }
                    }))
            }))
    }

    pub(super) fn menu_items(&self) -> &[Value] {
        let mut nodes = array(&self.menus);
        for id in &self.menu_path {
            let Some(node) = nodes.iter().find(|n| n["id"] == id.as_str()) else {
                return &[];
            };
            nodes = array(&node["children"]);
        }
        nodes
    }
    fn menu_overlay(&self, w: &Window, cx: &Context<Self>) -> Div {
        let left = self
            .menu_left
            .min((f32::from(w.viewport_size().width) - 288.).max(2.));
        let current = self
            .menu_path
            .last()
            .and_then(|id| command(array(&self.menus), id, true))
            .map(|(v, _)| string(&v["label"]))
            .unwrap_or_default();
        div()
            .absolute()
            .top(px(27.))
            .bottom_0()
            .left_0()
            .right_0()
            .occlude()
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(|s, _, _, cx| {
                    s.menu_path.clear();
                    cx.notify();
                }),
            )
            .child(
                div()
                    .id("menu-popup")
                    .absolute()
                    .top_0()
                    .left(px(left))
                    .w(px(286.))
                    .max_h_full()
                    .overflow_y_scroll()
                    .p(px(4.))
                    .bg(rgb(PANEL))
                    .border_1()
                    .border_color(rgb(BORDER))
                    .rounded(px(4.))
                    .shadow_lg()
                    .on_mouse_down(MouseButton::Left, |_, _, cx| cx.stop_propagation())
                    .when(self.menu_path.len() > 1, |d| {
                        d.child(
                            self.button(
                                "menu-back",
                                format!("‹   {current}"),
                                false,
                                |s, _, cx| {
                                    s.menu_path.pop();
                                    s.menu_index = 0;
                                    cx.notify();
                                },
                                cx,
                            )
                            .w_full(),
                        )
                    })
                    .children(self.menu_items().iter().enumerate().map(|(i, m)| {
                        let item = m.clone();
                        let key_selected = self
                            .menu_items()
                            .iter()
                            .filter(|v| {
                                v["enabled"] != false
                                    && !matches!(string(&v["kind"]), "separator" | "heading")
                            })
                            .nth(self.menu_index)
                            .is_some_and(|v| v["id"] == m["id"]);
                        let kind = string(&m["kind"]);
                        let enabled = m["enabled"] != false;
                        if matches!(kind, "text" | "select") {
                            let id = string(&m["id"]);
                            let mut control = div().flex().items_center();
                            if let Some(input) = self.menu_inputs.get(id) {
                                control =
                                    control.child(div().flex_1().min_w_0().child(input.clone()));
                            }
                            if kind == "select" {
                                let editable = m["editable"] == true;
                                control = control.child(
                                    div()
                                        .id(("menu-select", i))
                                        .when(!editable, |d| {
                                            d.flex_1().child(string(&m["value"]).to_owned())
                                        })
                                        .flex()
                                        .justify_between()
                                        .px(px(5.))
                                        .h(px(28.))
                                        .items_center()
                                        .bg(rgb(INPUT))
                                        .border_1()
                                        .border_color(rgb(BORDER))
                                        .child("⌄")
                                        .on_click(cx.listener(move |s, e: &ClickEvent, _, cx| {
                                            s.dialog.field_position = e.position();
                                            s.edit_menu(&item, cx);
                                        })),
                                );
                            }
                            return div()
                                .px(px(8.))
                                .pt(px(5.))
                                .pb(px(7.))
                                .child(
                                    div()
                                        .text_size(px(12.))
                                        .text_color(rgb(SECONDARY))
                                        .mb(px(4.))
                                        .child(string(&m["label"]).to_owned()),
                                )
                                .child(control)
                                .into_any_element();
                        }
                        if kind == "separator" {
                            return div()
                                .mx(px(5.))
                                .my(px(4.))
                                .h(px(1.))
                                .bg(rgb(BORDER))
                                .into_any_element();
                        }
                        if kind == "heading" {
                            return div()
                                .px(px(8.))
                                .pt(px(6.))
                                .text_size(px(12.))
                                .text_color(rgb(SECONDARY))
                                .child(string(&m["label"]).to_owned())
                                .into_any_element();
                        }
                        div()
                            .id(("menu-entry", i))
                            .min_h(px(27.))
                            .px(px(8.))
                            .py(px(3.))
                            .flex()
                            .gap(px(7.))
                            .items_center()
                            .rounded(px(2.))
                            .when(key_selected, |d| d.bg(rgb(HOVER)))
                            .when(!enabled, |d| d.opacity(0.48))
                            .when(enabled, |d| d.hover(|d| d.bg(rgb(HOVER))))
                            .child(
                                div()
                                    .size(px(12.))
                                    .flex_none()
                                    .when(m["checked"] == true, |d| {
                                        d.child(icon("check", 12., TEXT))
                                    }),
                            )
                            .child(div().flex_1().child(string(&m["label"]).to_owned()))
                            .when(kind == "menu", |d| d.child("›"))
                            .on_click(cx.listener(move |s, e: &ClickEvent, _, cx| {
                                s.dialog.field_position = e.position();
                                s.menu_index = 0;
                                s.invoke(&item, cx)
                            }))
                            .into_any_element()
                    }))
                    .with_animation("menu-open", entrance(140), |d, t| {
                        d.opacity(0.6 + 0.4 * t).top(px(-4. * (1. - t)))
                    }),
            )
    }

    fn tabs(&self, width: f32, cx: &Context<Self>) -> Div {
        let tab = |pane: &'static str, i: usize, label: &'static str, active: bool| {
            let preview = pane == "preview";
            div()
                .id(SharedString::from(format!("{pane}-tab-{i}")))
                .h_full()
                .flex()
                .items_center()
                .gap(px(6.))
                .px(px(if preview { 11. } else { 7. }))
                .text_color(rgb(if active { TEXT } else { SECONDARY }))
                .when(active, |d| d.bg(rgb(ACTIVE)))
                .when_else(preview, |d| d.border_t_2(), |d| d.border_b_2())
                .border_color(if active { rgb(ACCENT) } else { rgba(0) })
                .hover(|d| d.bg(rgb(HOVER)))
                .when(preview, |d| {
                    d.child(icon(
                        if i == 0 { "preview" } else { "dump" },
                        15.,
                        if active { ACCENT } else { SECONDARY },
                    ))
                })
                .child(label)
                .on_click(cx.listener(move |s, _, w, cx| {
                    w.focus(&s.focus, cx);
                    s.key_area = Some(pane);
                    s.send(json!({"type":"workspaceTab","pane":pane,"index":i}));
                }))
        };
        bar(30., TABS)
            .text_size(px(12.))
            .child(tab("preview", 0, "预览", self.preview_tab == 0))
            .child(tab("preview", 1, "序列化数据", self.preview_tab == 1))
            .child(div().flex_1())
            .child(
                div()
                    .w(px(width))
                    .h_full()
                    .flex()
                    .items_center()
                    .pl(px(9.))
                    .child(
                        div()
                            .mr(px(5.))
                            .flex()
                            .items_center()
                            .child(icon("explorer", 15., SECONDARY)),
                    )
                    .child("资源浏览")
                    .child(div().flex_1())
                    .children(
                        ["场景", "资源", "类型"]
                            .into_iter()
                            .enumerate()
                            .map(|(i, l)| tab("resources", i, l, self.tab == i)),
                    ),
            )
    }

    fn inspector(&self, height: f32, cx: &Context<Self>) -> Div {
        let needle = self.prop_filter.read(cx).text.trim().to_lowercase();
        let mut body = div()
            .id("properties-scroll")
            .track_scroll(&self.property_scroll)
            .flex_1()
            .min_h_0()
            .overflow_y_scroll();
        let mut any = false;
        for (i, (key, label)) in [("data", "数据"), ("source", "来源")]
            .into_iter()
            .enumerate()
        {
            let Some(fields) = self.inspector[key].as_object() else {
                continue;
            };
            let mut rows: Vec<_> = fields
                .iter()
                .filter(|(k, v)| {
                    needle.is_empty()
                        || k.to_lowercase().contains(&needle)
                        || string(v).to_lowercase().contains(&needle)
                })
                .collect();
            rows.sort_by(|a, b| a.0.cmp(b.0));
            if rows.is_empty() {
                continue;
            }
            any = true;
            body = body.child(
                div()
                    .id(("property-section", i))
                    .bg(rgb(RAISED))
                    .border_y_1()
                    .border_color(rgb(BORDER))
                    .px(px(10.))
                    .py(px(4.))
                    .child(format!(
                        "{}  {label}",
                        if self.folded[i] { "▸" } else { "▾" }
                    ))
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.folded[i] = !s.folded[i];
                        cx.notify();
                    })),
            );
            if !self.folded[i] {
                body = body.children(rows.into_iter().map(|(k, v)| {
                    div()
                        .flex()
                        .border_b_1()
                        .border_color(rgb(BORDER))
                        .child(
                            div()
                                .w(relative(0.38))
                                .px(px(8.))
                                .py(px(4.))
                                .border_r_1()
                                .border_color(rgb(BORDER))
                                .text_color(rgb(MUTED))
                                .child(k.clone()),
                        )
                        .child(
                            div()
                                .flex_1()
                                .px(px(8.))
                                .py(px(4.))
                                .truncate()
                                .child(string(v).to_owned()),
                        )
                }));
            }
        }
        div()
            .flex_none()
            .h(px(height))
            .flex()
            .flex_col()
            .bg(rgb(PANEL))
            .overflow_hidden()
            .child(
                bar(31., RAISED)
                    .border_b_1()
                    .border_color(rgb(BORDER))
                    .px(px(10.))
                    .gap(px(7.))
                    .child(icon("settings", 15., MUTED))
                    .child("属性")
                    .child(
                        div()
                            .truncate()
                            .text_color(rgb(MUTED))
                            .child(string(&self.inspector["title"]).to_owned()),
                    ),
            )
            .child(
                div()
                    .flex_none()
                    .px(px(8.))
                    .py(px(6.))
                    .child(self.prop_filter.clone()),
            )
            .child(self.scrolling(
                "inspector-bar",
                body.when(!any, |d| {
                    d.child(note(
                        if self.inspector["data"]
                            .as_object()
                            .is_some_and(|a| !a.is_empty())
                        {
                            "找不到匹配的属性"
                        } else {
                            "在资源浏览区选择一项即可查看属性。"
                        },
                    ))
                }),
                &self.property_scroll,
                cx,
            ))
    }

    pub(super) fn sheet(&self, tab: usize, available: f32, cx: &Context<Self>) -> Div {
        let t = &self.tables[tab];
        let map = tab == 3;
        let columns = if map {
            vec![0, 4, 1, 2, 3]
        } else {
            (0..t.columns.len()).collect()
        };
        let sum = columns
            .iter()
            .filter_map(|&i| t.columns.get(i))
            .map(|v| v.1)
            .sum::<f32>();
        let width = sum.max(available);
        let rev = t.revision;
        let header=bar(if map{34.}else{24.},RAISED).border_y_1().border_color(rgb(BORDER)).children(columns.into_iter().filter_map(|i| {
            let (name,col)=t.columns.get(i)?;
            let col=if map {self.dialog.map_columns[i]} else {*col};
            Some(div().id(("heading",i)).relative().h_full().w(px(col)).flex_none().flex().items_center().px(px(if map {12.} else {8.})).when(!map,|d|d.border_r_1().border_color(rgb(BORDER)))
            .when(map&&i==0,|d|d.child(div().id("select-map-all").mr(px(12.)).child(ui::checkbox(t.count>0&&number(&self.dialog.selection["count"])==t.count)).on_click(cx.listener(move|s,_,_,cx|{
                s.send(if number(&s.dialog.selection["count"])==s.tables[3].count{json!({"type":"mapCommand","view":"map","id":"clearSelection"})}else{json!({"type":"assetSelectAll","view":"map","revision":rev})});cx.stop_propagation();}))))
            .child(format!("{}{}",name,if t.sort==Some(i) {if t.reverse{" ↓"}else{" ↑"}}else{""}))
            .on_click(cx.listener(move|s,_,_,_|s.send(json!({"type":"assetSort","column":i,"view":VIEWS[tab],"revision":rev}))))
            .child(div().id(("column-resize",i)).absolute().right_0().top_0().bottom_0().w(px(5.)).cursor_col_resize()
                .on_mouse_down(MouseButton::Left,cx.listener(move|s,e:&MouseDownEvent,_,cx|{s.resizing=Some(Resize::Column{tab,index:i,start:f32::from(e.position.x),width:col});cx.stop_propagation();}))))
        }));
        let h = &t.horizontal;
        let list = self.table(tab, cx);
        let v = t.scroll.0.borrow().base_handle.clone();
        let show_v = v.max_offset().y > px(0.);
        let show_h = sum > available - if show_v { 15. } else { 0. };
        let sheet = div()
            .id(("sheet-scroll", tab))
            .text_size(px(12.))
            .line_height(px(16.2))
            .track_scroll(h)
            .flex_1()
            .min_w_0()
            .min_h_0()
            .overflow_x_scroll()
            .bg(rgb(BG))
            .child(
                div()
                    .w(px(width))
                    .h_full()
                    .flex()
                    .flex_col()
                    .child(header)
                    .when_else(
                        t.count > 0,
                        |d| d.child(list),
                        |d| {
                            d.child(
                                note(if map {
                                    self.dialog.map_empty_message()
                                } else if self.search.read(cx).text.is_empty() {
                                    "尚未加载资源"
                                } else {
                                    "找不到匹配的资源"
                                })
                                .when(map, |d| d.mt(px(12.)).text_center()),
                            )
                        },
                    ),
            );
        div()
            .flex_1()
            .min_h_0()
            .flex()
            .flex_col()
            .child(self.scrolling(if map { "map-v" } else { "assets-v" }, sheet, &v, cx))
            .when(show_h, |d| {
                d.child(self.scrollbar(if map { "map-h" } else { "assets-h" }, h, true, cx))
            })
    }

    fn explorer(&self, width: f32, height: f32, cx: &Context<Self>) -> Div {
        let tab = self.tab;
        let count = self.tables[tab].count;
        let area = div()
            .flex_1()
            .min_h_0()
            .flex()
            .flex_col()
            .overflow_hidden()
            .when(tab != 2, |d| {
                d.child(
                    bar(37., PANEL)
                        .px(px(8.))
                        .gap(px(8.))
                        .child(div().flex_1().min_w_0().child(if tab == 0 {
                            self.scene_search.clone()
                        } else {
                            self.search.clone()
                        }))
                        .when(tab == 1, |d| {
                            d.child(div().text_color(rgb(MUTED)).child(grouped(count)))
                        }),
                )
            })
            .when(tab == 2, |d| {
                d.child(
                    bar(23., RAISED)
                        .px(px(8.))
                        .gap(px(5.))
                        .text_color(rgb(MUTED))
                        .child(div().w(px(44.)).child("类型 ID"))
                        .child(div().flex_1().child("名称"))
                        .child(div().w(relative(0.25)).child("Unity 版本")),
                )
            })
            .when_else(
                tab == 1,
                |d| d.child(self.sheet(1, width, cx)),
                |d| {
                    if count == 0 {
                        d.child(note(if tab == 0 {
                            "尚未加载场景层级"
                        } else {
                            "尚未加载资源类型"
                        }))
                    } else {
                        let h = self.tables[tab].scroll.0.borrow().base_handle.clone();
                        d.child(self.scrolling("tree-v", self.table(tab, cx), &h, cx))
                    }
                },
            );
        div()
            .w(px(width))
            .flex_none()
            .min_h_0()
            .bg(rgb(PANEL))
            .text_size(px(12.))
            .flex()
            .flex_col()
            .child(area)
            .child(
                div()
                    .id("prop-resize")
                    .h(px(5.))
                    .flex_none()
                    .bg(rgb(TABS))
                    .cursor_row_resize()
                    .hover(|d| d.bg(rgb(ACCENT)))
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, _, w, cx| {
                            w.focus(&s.focus, cx);
                            s.key_area = Some("prop-resize");
                            s.resizing = Some(Resize::Properties);
                        }),
                    ),
            )
            .child(self.inspector(self.properties_height.min(height * 0.7), cx))
    }
}

pub(super) fn grouped(n: usize) -> String {
    let n = n.to_string();
    let mut out = String::new();
    for (i, c) in n.chars().enumerate() {
        if i > 0 && (n.len() - i).is_multiple_of(3) {
            out.push(',');
        }
        out.push(c);
    }
    out
}

// Match the map's CSS grid minmax(minimum, Nfr) tracks. A dragged column keeps its pixel width.
fn map_column_widths(table: &Table, available: f32) -> [f32; 5] {
    let mut weights = [1.45, 1.6, 1., 0.85, 1.];
    let mut widths = std::array::from_fn(|i| table.columns.get(i).map_or(0., |c| c.1));
    let mut space = available;
    for &i in &table.fixed_columns {
        if i < widths.len() {
            weights[i] = 0.;
            space -= widths[i];
        }
    }
    loop {
        let weight: f32 = weights.iter().sum();
        if weight == 0. {
            break;
        }
        let unit = space / weight;
        if let Some(i) = (0..5).find(|&i| weights[i] > 0. && widths[i] > unit * weights[i]) {
            space -= widths[i];
            weights[i] = 0.;
        } else {
            for i in 0..5 {
                if weights[i] > 0. {
                    widths[i] = unit * weights[i];
                }
            }
            break;
        }
    }
    widths
}

impl Render for Studio {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        if let Some(title) = self.title.take() {
            w.set_window_title(&title);
        }
        let size = w.viewport_size();
        let ww = f32::from(size.width);
        let wh = f32::from(size.height);
        self.dialog.map_narrow = ww - 30. <= 1020.;
        self.dialog.side_width = ((ww - 58.) * 0.23).clamp(248., 335.);
        self.dialog.map_width = (ww
            - 60.
            - if self.dialog.map_narrow {
                0.
            } else {
                self.dialog.side_width
            })
        .max(1.);
        self.dialog.map_columns = map_column_widths(&self.tables[3], self.dialog.map_width);
        let ew = self.explorer_width.min((ww - 230.).max(80.));
        let body_h = (wh - 146.).max(0.);
        div().size_full().relative().flex().flex_col().bg(rgb(BG)).text_color(rgb(TEXT)).font_family("Dream Han Sans SC").text_size(px(13.)).line_height(px(17.55))
        .track_focus(&self.focus).on_key_down(cx.listener(Self::keyboard))
        .on_drop(cx.listener(|s,paths:&ExternalPaths,_,_|s.send(json!({"type":if s.dialog.name=="map"{"mapPaths"}else{"loadPaths"},"paths":paths.paths()}))))
        .on_mouse_move(cx.listener(move|s,e:&MouseMoveEvent,_,cx|{
            if e.pressed_button!=Some(MouseButton::Left){s.resizing=None;s.scroll_drag=None;return;}
            if s.audio_drag.is_some(){s.move_audio(e.position.x,false);cx.notify();return;}
            if let Some(drag)=&s.scroll_drag{drag.update(e.position);cx.notify();return;}
            match s.resizing {
                Some(Resize::Explorer)=>s.explorer_width=(ww-f32::from(e.position.x)).clamp(235.,(ww-230.).max(235.)),
                Some(Resize::Properties)=>s.properties_height=(wh-26.-f32::from(e.position.y)).clamp(96.,(body_h-100.).max(96.)),
                Some(Resize::Column{tab,index,start,width})=>{let t=&mut s.tables[tab];if let Some(col)=t.columns.get_mut(index){col.1=(width+f32::from(e.position.x)-start).max(42.);t.fixed_columns.insert(index);}},
                None=>return
            }cx.notify();
        })).on_mouse_up(MouseButton::Left,cx.listener(|s,e:&MouseUpEvent,_,cx|{s.resizing=None;s.scroll_drag=None;if s.audio_drag.is_some(){s.move_audio(e.position.x,true);cx.notify();}}))
        .child(self.menubar(cx)).child(self.ribbon(cx)).child(self.tabs(ew,cx))
        .child(div().flex_1().min_h_0().flex().child(div().flex_1().min_w_0().relative().overflow_hidden().child(self.preview((ww-ew-5.).max(1.),body_h,cx)))
            .child(div().id("explorer-resize").w(px(5.)).flex_none().bg(rgb(TABS)).cursor_col_resize().hover(|d|d.bg(rgb(ACCENT)))
            .on_mouse_down(MouseButton::Left,cx.listener(|s,_,w,cx|{w.focus(&s.focus,cx);s.key_area=Some("explorer-resize");s.resizing=Some(Resize::Explorer);}))).child(self.explorer(ew,body_h,cx)))
        .child(bar(26.,TITLE).px(px(8.)).gap(px(12.)).text_size(px(12.)).border_t_1().border_color(rgb(TABS)).child(div().flex_1().truncate().child(self.status.clone()))
            .when(self.busy,|d|d.child(div().w(px(95.)).h(px(6.)).bg(rgb(RAISED)).child(div().h_full().w(relative((self.progress as f32/100.).clamp(0.,1.))).bg(rgb(ACCENT))))))
        .when(!self.menu_path.is_empty(),|d|d.child(self.menu_overlay(w,cx)))
        .when(!self.context_menu.is_null(),|d|d.child(self.context_overlay(w,cx)))
        .when(!self.dialog.name.is_empty(),|d|{
            let (width,height)=match self.dialog.name.as_str(){"map"=>(ww-28.,wh-34.),"about"=>((ww-30.).min(570.),(wh-34.).min(670.)),_=>((ww-30.).min(720.),(wh-34.).min(760.))};
            d.child(div().absolute().inset_0().occlude().flex().items_center().justify_center().bg(rgba(0x00000077)).child(
                div().relative().w(px(width.max(1.))).h(px(height.max(1.))).bg(rgb(PANEL)).border_1().border_color(rgb(BORDER)).rounded(px(5.)).overflow_hidden().shadow_xl().child(self.panel(cx))))
        }).when(self.dialog.field_open(),|d|d.child(self.field_popup(w,cx)))
    }
}
