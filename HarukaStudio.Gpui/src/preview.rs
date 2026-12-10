use super::*;
use ::image::{Frame, Rgba, RgbaImage};

/// Project the same 27px grid as Preview.vue's rotateX(55deg), perspective(280px) floor.
pub(super) fn floor(w: u32, h: u32) -> Arc<RenderImage> {
    let (width, height) = (w as f32, h as f32);
    let (sin, cos) = 55f32.to_radians().sin_cos();
    let plane_height = height * 0.55 * 2.30;
    let grid = RgbaImage::from_fn(w, h, |x, y| {
        let (x, y) = (x as f32 + 0.5, y as f32 + 0.5);
        let radius = (((x - width * 0.5) / (width * std::f32::consts::FRAC_1_SQRT_2)).powi(2)
            + ((y - height * 0.54) / (height * 0.764)).powi(2))
        .sqrt();
        let mut grey = 54. - 4. * (radius / 0.84).min(1.);
        let dy = y - height * 0.45;
        if dy > 0. {
            let scale = 1. + dy * sin / (280. * cos);
            let v = dy / (cos * scale);
            let u = (x - width * 0.5) / scale + width * 1.75;
            let coverage = |coord: f32, project: f32| {
                let pos = coord.rem_euclid(27.);
                ((0.5 - (pos - 0.5).abs()) * project + 0.5).clamp(0., 1.)
            };
            let alpha = (v / (plane_height * 0.30)).min(1.) * 0.733
                + ((v / plane_height - 0.30) / 0.25).clamp(0., 1.) * 0.267;
            grey += (203. - grey)
                * 0.12
                * alpha
                * coverage(u, scale).max(coverage(v, cos * scale * scale));
        }
        let g = grey.round() as u8;
        Rgba([g + 5, g, g, 255])
    });
    Arc::new(RenderImage::new([Frame::new(grid)]))
}
impl Studio {
    pub(super) fn preview(
        &mut self,
        width: f32,
        height: f32,
        cx: &mut Context<Self>,
    ) -> AnyElement {
        let preview = &self.previews[self.preview_tab];
        let mode = string(&preview.meta["mode"]);
        let revision = number(&preview.meta["revision"]);
        let info = string(&preview.meta["info"]);
        let pane = div().relative().size_full().overflow_hidden().bg(rgb(BG));
        let content = match mode {
            "" | "background" => {
                let label = string(&preview.meta["label"]);
                let blank = label.is_empty();
                let dims = (width.round().max(1.) as u32, height.round().max(1.) as u32);
                if self.floor_image.as_ref().map(|(size, _)| *size) != Some(dims) {
                    if let Some((_, old)) = self.floor_image.take() {
                        cx.drop_image(old, None);
                    }
                    self.floor_image = Some((dims, floor(dims.0, dims.1)));
                }
                pane.child(img(self.floor_image.as_ref().unwrap().1.clone()).absolute().inset_0().size_full())
                .child(div().absolute().inset_0().pb(px(height*0.12)).flex().items_center().justify_center()
                    .child(div().flex().flex_col().items_center().max_w(px(420.))
                    .child(img(welcome_icon()).w(px(49.)).h(px(53.)))
                    .child(div().mt(px(19.)).mb(px(5.)).text_size(px(19.)).line_height(px(24.32)).font_weight(FontWeight::SEMIBOLD).child(if blank{"资源预览"}else{label}.to_owned()))
                    .child(div().text_color(rgb(MUTED)).line_height(px(19.5)).child(if blank{"拖入文件，或在资源浏览区选择资源。"}else{"打开「序列化数据」查看此资源的内容。"}))
                    .child(div().id("welcome-action").mt(px(15.)).px(px(11.)).py(px(5.)).bg(rgb(RAISED)).border_1().border_color(rgb(0xa68d60)).rounded(px(4.))
                        .flex().gap(px(7.)).items_center().hover(|d|d.border_color(rgb(ACCENT))).cursor_pointer().when(blank,|d|d.child(icon("folder",15.,ACCENT)))
                        .child(if blank{"打开文件…"}else{"查看序列化数据"}).on_click(cx.listener(move|s,_,_,cx|if blank{s.pick(false,false,cx)}else{s.send(json!({"type":"previewInspect","view":"preview","revision":revision}));}))))
                    .with_animation("preview-enter",entrance(180),|d,t|d.opacity(0.55+0.45*t).top(px(5.*(1.-t))))).into_any_element()
            }
            "image" => {
                let checker = canvas(
                    |_, _, _| (),
                    |b, _, w, _| {
                        w.paint_quad(fill(b, rgb(BG)));
                        let row = (f32::from(b.size.height) / 10.).ceil() as usize;
                        let cols = (f32::from(b.size.width) / 10.).ceil() as usize;
                        for y in 0..row {
                            for x in ((y + 1) % 2..cols).step_by(2) {
                                w.paint_quad(fill(
                                    Bounds::new(
                                        b.origin + point(px(x as f32 * 10.), px(y as f32 * 10.)),
                                        size(px(10.), px(10.)),
                                    ),
                                    rgb(RAISED),
                                ));
                            }
                        }
                    },
                )
                .absolute()
                .size_full();
                pane.id("texture-preview").flex().items_center().justify_center().child(checker)
                .when_some(preview.image.clone(),|d,image|{let width=number(&preview.meta["width"]) as f32;
                    d.child(img(image).w(px(width)).h_full().max_w_full().object_fit(ObjectFit::Contain))})
                .on_mouse_down(MouseButton::Right,cx.listener(move|s,e:&MouseDownEvent,_,_|s.send(json!({"type":"previewImageMenu","view":"preview","revision":revision,"x":f32::from(e.position.x),"y":f32::from(e.position.y)}))))
                .child(info_badge(info)).into_any_element()
            }
            "font" => pane
                .id("sample")
                .overflow_scroll()
                .px(px(8.))
                .py(px(4.))
                .when_some(preview.image.clone(), |d, image| {
                    d.child(img(image).w(px(900.)).h(px(180.)))
                })
                .child(info_badge(info))
                .into_any_element(),
            "model" => pane
                .when_some(preview.mesh.clone(), |d, m| d.child(m))
                .child(info_badge(info))
                .into_any_element(),
            "bindata" => pane
                .flex()
                .when_some(preview.bin.clone(), |d, b| {
                    let handle = b.read(cx).report_scroll.clone();
                    d.child(self.scrolling(
                        "bin-scroll",
                        div().flex_1().min_w_0().h_full().child(b),
                        &handle,
                        cx,
                    ))
                })
                .child(info_badge(info))
                .into_any_element(),
            "audio" => {
                let a = &preview.meta["audio"];
                pane.flex().items_center().justify_center().child(div().w(px(450.)).max_w_full().px(px(16.)).pt(px(38.)).pb(px(16.)).flex().flex_col()
                .child(div().flex().gap(px(8.)).child(string(&a["status"]).to_owned()).child(string(&a["frequency"]).to_owned()).child(div().flex_1()).child(string(&a["time"]).to_owned()))
                .child(div().my(px(8.)).child(self.audio_slider("seek","",number(&a["position"]),number(&a["positionMax"]),revision,cx)))
                .child(div().flex().items_center().gap(px(8.)).children([("play","播放"),("pause",a["pauseLabel"].as_str().unwrap_or("暂停")),("stop","停止"),("loop","循环")].map(|(id,label)|self.button(id,label.to_owned(),id=="loop" && a["loop"]==true,move|s,_,_|s.send(json!({"type":"audioCommand","view":"preview","revision":revision,"action":id})),cx)))
                    .child(div().flex_1()).child(div().w(px(106.)).child(self.audio_slider("volume","音量",number(&a["volume"]),number(&a["volumeMax"]).max(1),revision,cx))))
                .child(div().mt(px(14.)).text_size(px(11.)).text_color(rgb(MUTED)).child(string(&a["attribution"]).to_owned()))).child(info_badge(info)).into_any_element()
            }
            _ => {
                let tab = self.preview_tab;
                let scroll = &preview.text_scroll;
                let handle = scroll.0.borrow().base_handle.clone();
                let list = uniform_list(
                    ("text", revision),
                    preview.lines.len(),
                    cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
                        range
                            .map(|i| {
                                let p = &s.previews[tab];
                                let line = p.lines[i].clone();
                                let (a, b) = p.selection;
                                let (a, b) = (a.min(b), a.max(b));
                                let range = if i < a.0 || i > b.0 {
                                    0..0
                                } else {
                                    (if i == a.0 { a.1 } else { 0 })..(if i == b.0 {
                                        b.1
                                    } else {
                                        line.len()
                                    })
                                };
                                let text = StyledText::new(line).with_highlights(
                                    (!range.is_empty()).then_some((
                                        range,
                                        HighlightStyle {
                                            background_color: Some(rgb(SELECTED).into()),
                                            ..Default::default()
                                        },
                                    )),
                                );
                                let layout = text.layout().clone();
                                let drag = layout.clone();
                                div()
                                    .id(("text-line", i))
                                    .h(px(19.))
                                    .cursor_text()
                                    .whitespace_nowrap()
                                    .child(text)
                                    .on_mouse_down(
                                        MouseButton::Left,
                                        cx.listener(move |s, e: &MouseDownEvent, w, cx| {
                                            let pos = layout
                                                .index_for_position(e.position)
                                                .unwrap_or_else(|i| i);
                                            let p = &mut s.previews[tab];
                                            s.key_area = Some("text");
                                            w.focus(&s.focus, cx);
                                            if e.click_count >= 2 {
                                                p.selection = ((i, 0), (i, p.lines[i].len()));
                                            } else if e.modifiers.shift {
                                                p.selection.1 = (i, pos);
                                            } else {
                                                p.selection = ((i, pos), (i, pos));
                                            }
                                            cx.notify();
                                        }),
                                    )
                                    .on_mouse_move(cx.listener(
                                        move |s, e: &MouseMoveEvent, _, cx| {
                                            if e.pressed_button == Some(MouseButton::Left)
                                                && s.key_area == Some("text")
                                            {
                                                s.previews[tab].selection.1 = (
                                                    i,
                                                    drag.index_for_position(e.position)
                                                        .unwrap_or_else(|i| i),
                                                );
                                                cx.notify();
                                            }
                                        },
                                    ))
                            })
                            .collect()
                    }),
                )
                .with_width_from_item(preview.widest)
                .with_horizontal_sizing_behavior(ListHorizontalSizingBehavior::Unconstrained)
                .track_scroll(scroll)
                .flex_1()
                .min_h_0();
                pane.flex()
                    .flex_col()
                    .px(px(7.))
                    .py(px(5.))
                    .child(self.scrolling("text-v", list, &handle, cx))
                    .when(handle.max_offset().x > px(0.), |d| {
                        d.child(self.scrollbar("text-h", &handle, true, cx))
                    })
                    .child(info_badge(info))
                    .into_any_element()
            }
        };
        content.into_any_element()
    }
}
fn welcome_icon() -> Arc<Image> {
    static ICON: std::sync::LazyLock<Arc<Image>> = std::sync::LazyLock::new(|| {
        Arc::new(Image::from_bytes(
            ImageFormat::Svg,
            include_bytes!("icons/welcome.svg").to_vec(),
        ))
    });
    ICON.clone()
}
fn info_badge(text: &str) -> Div {
    div()
        .absolute()
        .top(px(4.))
        .left(px(5.))
        .when(!text.is_empty(), |d| {
            d.px(px(6.))
                .py(px(3.))
                .bg(rgba(0x26262ce6))
                .text_size(px(12.))
                .line_height(px(16.8))
                .child(text.to_owned())
        })
}
