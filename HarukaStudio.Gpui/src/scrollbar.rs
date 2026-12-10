use super::*;

pub(super) struct Drag {
    pub handle: ScrollHandle,
    pub horizontal: bool,
    pub start: f32,
    pub offset: f32,
    pub scale: f32,
}
impl Drag {
    pub fn update(&self, p: Point<Pixels>) {
        let mut offset = self.handle.offset();
        let (at, max) = if self.horizontal {
            (p.x, self.handle.max_offset().x)
        } else {
            (p.y, self.handle.max_offset().y)
        };
        let value =
            px((self.offset - (f32::from(at) - self.start) * self.scale)
                .clamp(-f32::from(max), 0.));
        if self.horizontal {
            offset.x = value;
        } else {
            offset.y = value;
        }
        self.handle.set_offset(offset);
    }
}
impl Studio {
    /// Paint against the scroll handle after layout, so the thumb follows wheel and keyboard scrolling too.
    pub(super) fn scrollbar(
        &self,
        id: &'static str,
        handle: &ScrollHandle,
        horizontal: bool,
        cx: &Context<Self>,
    ) -> Stateful<Div> {
        let h = handle.clone();
        let mouse = handle.clone();
        let bounds = std::rc::Rc::new(std::cell::Cell::new(Bounds::<Pixels>::default()));
        let saved = bounds.clone();
        div()
            .id(id)
            .relative()
            .flex_none()
            .when_else(
                horizontal,
                |d| d.w_full().h(px(15.)),
                |d| d.h_full().w(px(15.)),
            )
            .bg(rgb(PANEL))
            .child(
                canvas(
                    |_, _, _| (),
                    move |b, _, w, _| {
                        saved.set(b);
                        let (length, viewport, max, offset) = if horizontal {
                            (
                                b.size.width,
                                h.bounds().size.width,
                                h.max_offset().x,
                                h.offset().x,
                            )
                        } else {
                            (
                                b.size.height,
                                h.bounds().size.height,
                                h.max_offset().y,
                                h.offset().y,
                            )
                        };
                        let track = (f32::from(length) - 32.).max(1.);
                        let thumb = (track * f32::from(viewport)
                            / f32::from(viewport + max).max(1.))
                        .clamp(12f32.min(track), track);
                        let start = 16.
                            + (track - thumb)
                                * (-f32::from(offset) / f32::from(max).max(1.)).clamp(0., 1.);
                        let (pos, size) = if horizontal {
                            (point(px(start), px(3.)), size(px(thumb), px(9.)))
                        } else {
                            (point(px(3.), px(start)), size(px(9.), px(thumb)))
                        };
                        w.paint_quad(quad(
                            Bounds::new(b.origin + pos, size),
                            px(5.),
                            rgb(BORDER),
                            Edges::default(),
                            rgb(BORDER),
                            BorderStyle::Solid,
                        ));
                        for (n, sign) in [(7.5, -1.), (f32::from(length) - 7.5, 1.)] {
                            let mut p = PathBuilder::fill();
                            let f = |a: f32, c: f32| {
                                b.origin
                                    + if horizontal {
                                        point(px(n + a * sign), px(7.5 + c))
                                    } else {
                                        point(px(7.5 + c), px(n + a * sign))
                                    }
                            };
                            p.move_to(f(3., 0.));
                            p.line_to(f(-2.5, -4.));
                            p.line_to(f(-2.5, 4.));
                            p.close();
                            if let Ok(path) = p.build() {
                                w.paint_path(path, rgb(BORDER));
                            }
                        }
                    },
                )
                .size_full(),
            )
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                    let b = bounds.get();
                    let (at, origin, length, viewport, max, mut offset) = if horizontal {
                        (
                            e.position.x,
                            b.left(),
                            b.size.width,
                            mouse.bounds().size.width,
                            mouse.max_offset().x,
                            mouse.offset().x,
                        )
                    } else {
                        (
                            e.position.y,
                            b.top(),
                            b.size.height,
                            mouse.bounds().size.height,
                            mouse.max_offset().y,
                            mouse.offset().y,
                        )
                    };
                    let pos = f32::from(at - origin);
                    let max = f32::from(max);
                    let track = (f32::from(length) - 32.).max(1.);
                    let thumb = (track * f32::from(viewport) / (f32::from(viewport) + max).max(1.))
                        .clamp(12f32.min(track), track);
                    let start =
                        16. + (track - thumb) * (-f32::from(offset) / max.max(1.)).clamp(0., 1.);
                    let step = if pos < 16. {
                        40.
                    } else if pos > f32::from(length) - 16. {
                        -40.
                    } else if pos < start {
                        f32::from(viewport)
                    } else if pos > start + thumb {
                        -f32::from(viewport)
                    } else {
                        0.
                    };
                    if step == 0. {
                        s.scroll_drag = Some(Drag {
                            handle: mouse.clone(),
                            horizontal,
                            start: f32::from(at),
                            offset: f32::from(offset),
                            scale: max / (track - thumb).max(1.),
                        });
                    } else {
                        offset = px((f32::from(offset) + step).clamp(-max, 0.));
                        let mut v = mouse.offset();
                        if horizontal {
                            v.x = offset;
                        } else {
                            v.y = offset;
                        }
                        mouse.set_offset(v);
                    }
                    cx.notify();
                }),
            )
    }
    pub(super) fn scrolling(
        &self,
        id: &'static str,
        body: impl IntoElement,
        handle: &ScrollHandle,
        cx: &Context<Self>,
    ) -> Div {
        let visible = handle.max_offset().y > px(0.);
        let h = handle.clone();
        let view = cx.weak_entity();
        div()
            .relative()
            .flex()
            .flex_1()
            .min_w_0()
            .min_h_0()
            .child(body)
            .when(visible, |d| d.child(self.scrollbar(id, handle, false, cx)))
            .child(
                canvas(
                    |_, _, _| (),
                    move |_, _, w, _| {
                        if visible != (h.max_offset().y > px(0.)) {
                            let id = view.entity_id();
                            w.on_next_frame(move |_, cx| cx.notify(id));
                        }
                    },
                )
                .absolute()
                .top_0()
                .left_0()
                .size(px(1.)),
            )
    }
}
