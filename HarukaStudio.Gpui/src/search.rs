use gpui::prelude::*;
use gpui::*;
use std::ops::Range;

pub struct Edited(pub String);
impl EventEmitter<Edited> for Search {}
pub struct Submit(pub String, pub Modifiers);
pub struct Search {
    pub text: String,
    pub focus: FocusHandle,
    placeholder: String,
    with_icon: bool,
    pub height: f32,
    anchor: usize,
    selection: Range<usize>,
    marked: Option<Range<usize>>,
}

impl EventEmitter<Submit> for Search {}

impl Search {
    pub fn new(cx: &mut Context<Self>) -> Self {
        Self::labeled("", false, cx)
    }

    pub fn labeled(placeholder: &str, with_icon: bool, cx: &mut Context<Self>) -> Self {
        Self {
            placeholder: placeholder.into(),
            with_icon,
            height: 25.,
            text: String::new(),
            focus: cx.focus_handle(),
            selection: 0..0,
            anchor: 0,
            marked: None,
        }
    }

    pub fn reset(&mut self, text: String, cx: &mut Context<Self>) {
        if text != self.text {
            self.anchor = text.len();
            self.selection = text.len()..text.len();
            self.marked = None;
            self.text = text;
            cx.notify();
        }
    }

    fn utf16(&self, byte: usize) -> usize {
        self.text[..byte].encode_utf16().count()
    }

    fn byte(&self, index: usize) -> usize {
        let mut units = 0;
        for (offset, ch) in self.text.char_indices() {
            if units + ch.len_utf16() > index {
                return offset;
            }
            units += ch.len_utf16();
        }
        self.text.len()
    }

    fn replace(&mut self, range: Option<Range<usize>>, text: &str) -> Range<usize> {
        let range = range
            .map(|r| self.byte(r.start)..self.byte(r.end))
            .or(self.marked.take())
            .unwrap_or_else(|| self.selection.clone());
        let text = text.replace(['\r', '\n'], " ");
        self.text.replace_range(range.clone(), &text);
        let end = range.start + text.len();
        self.anchor = end;
        self.selection = end..end;
        range.start..end
    }

    fn key(&mut self, event: &KeyDownEvent, window: &mut Window, cx: &mut Context<Self>) {
        if self.marked.is_some() {
            return;
        }
        let before = self.text.clone();
        let key = &event.keystroke;
        let cursor = if self.anchor == self.selection.end {
            self.selection.start
        } else {
            self.selection.end
        };
        let previous = self.text[..cursor]
            .char_indices()
            .next_back()
            .map_or(0, |p| p.0);
        let next = cursor + self.text[cursor..].chars().next().map_or(0, char::len_utf8);
        match (key.modifiers.control, key.key.as_str()) {
            (_, "enter") => cx.emit(Submit(self.text.clone(), key.modifiers)),
            (true, "a") => {
                self.anchor = 0;
                self.selection = 0..self.text.len();
            }
            (true, "v") => {
                if let Some(s) = cx.read_from_clipboard().and_then(|i| i.text()) {
                    self.replace(None, &s);
                }
            }
            (true, "c" | "x") => {
                cx.write_to_clipboard(ClipboardItem::new_string(
                    self.text[self.selection.clone()].into(),
                ));
                if key.key == "x" {
                    self.replace(None, "");
                }
            }
            (_, "backspace" | "delete") => {
                if self.selection.is_empty() {
                    self.selection = if key.key == "backspace" {
                        previous..cursor
                    } else {
                        cursor..next
                    };
                }
                self.replace(None, "");
            }
            (_, "left" | "right" | "home" | "end") => {
                let to = match key.key.as_str() {
                    "left" => previous,
                    "right" => next,
                    "home" => 0,
                    _ => self.text.len(),
                };
                if !key.modifiers.shift {
                    self.anchor = to;
                }
                self.selection = self.anchor.min(to)..self.anchor.max(to);
            }
            _ => return,
        }
        if self.text != before {
            cx.emit(Edited(self.text.clone()));
        }
        cx.stop_propagation();
        window.notify_text_input_changed(&self.focus);
        cx.notify();
    }
}

impl EntityInputHandler for Search {
    fn text_for_range(
        &mut self,
        r: Range<usize>,
        actual: &mut Option<Range<usize>>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<String> {
        let bytes = self.byte(r.start)..self.byte(r.end);
        *actual = Some(self.utf16(bytes.start)..self.utf16(bytes.end));
        Some(self.text[bytes].into())
    }
    fn selected_text_range(
        &mut self,
        _: bool,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<UTF16Selection> {
        Some(UTF16Selection {
            range: self.utf16(self.selection.start)..self.utf16(self.selection.end),
            reversed: false,
        })
    }
    fn set_selected_text_range(&mut self, r: Range<usize>, w: &mut Window, cx: &mut Context<Self>) {
        self.selection = self.byte(r.start)..self.byte(r.end);
        w.notify_text_selection_changed(&self.focus);
        cx.notify();
    }
    fn marked_text_range(&self, _: &mut Window, _: &mut Context<Self>) -> Option<Range<usize>> {
        self.marked
            .as_ref()
            .map(|r| self.utf16(r.start)..self.utf16(r.end))
    }
    fn unmark_text(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        self.marked = None;
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    fn replace_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        s: &str,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        self.replace(r, s);
        cx.emit(Edited(self.text.clone()));
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    fn replace_and_mark_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        s: &str,
        selected: Option<Range<usize>>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        let inserted = self.replace(r, s);
        if let Some(range) = selected {
            let start = self.utf16(inserted.start);
            let length = self.utf16(inserted.end) - start;
            self.selection = self.byte(start + range.start.min(length))
                ..self.byte(start + range.end.min(length));
        }
        self.marked = (!inserted.is_empty()).then_some(inserted);
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    fn bounds_for_range(
        &mut self,
        _: Range<usize>,
        bounds: Bounds<Pixels>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<Bounds<Pixels>> {
        Some(bounds)
    }
    fn character_index_for_point(
        &mut self,
        _: Point<Pixels>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<usize> {
        None
    }
}

impl Render for Search {
    fn render(&mut self, window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let entity = cx.entity();
        let focus = self.focus.clone();
        let active = focus.is_focused(window);
        let selection = self.selection.clone();
        let text = StyledText::new(self.text.clone()).with_highlights(
            (active && !selection.is_empty()).then_some((
                selection.clone(),
                HighlightStyle {
                    background_color: Some(rgb(crate::SELECTED).into()),
                    ..Default::default()
                },
            )),
        );
        let at = text.layout().clone();
        let drag = at.clone();
        let caret = at.clone();
        div()
            .id("search")
            .relative()
            .flex()
            .items_center()
            .px(px(if self.height == 34. { 10. } else { 6. }))
            .when(self.height == 34., |d| d.pr(px(63.)))
            .h(px(self.height))
            .w_full()
            .overflow_hidden()
            .rounded(px(if self.height == 34. { 5. } else { 3. }))
            .border_1()
            .border_color(rgb(if active { crate::ACCENT } else { crate::BORDER }))
            .bg(rgb(crate::INPUT))
            .track_focus(&focus)
            .cursor_text()
            .on_key_down(cx.listener(Self::key))
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, w, cx| {
                    w.focus(&s.focus, cx);
                    let pos = if s.text.is_empty() {
                        0
                    } else {
                        at.index_for_position(e.position)
                            .unwrap_or_else(|i| i)
                            .min(s.text.len())
                    };
                    if e.click_count == 2 {
                        s.anchor = 0;
                        s.selection = 0..s.text.len();
                    } else {
                        if !e.modifiers.shift {
                            s.anchor = pos;
                        }
                        s.selection = s.anchor.min(pos)..s.anchor.max(pos);
                    }
                    cx.notify();
                }),
            )
            .on_mouse_move(cx.listener(move |s, e: &MouseMoveEvent, w, cx| {
                if !s.text.is_empty()
                    && s.focus.is_focused(w)
                    && e.pressed_button == Some(MouseButton::Left)
                {
                    let pos = drag
                        .index_for_position(e.position)
                        .unwrap_or_else(|i| i)
                        .min(s.text.len());
                    s.selection = s.anchor.min(pos)..s.anchor.max(pos);
                    cx.notify();
                }
            }))
            .when(self.with_icon, |d| {
                d.child(
                    div()
                        .mr(px(6.))
                        .flex()
                        .items_center()
                        .child(crate::ui::icon("tree-search", 13., crate::MUTED)),
                )
            })
            .child(
                div()
                    .relative()
                    .flex_1()
                    .min_w_0()
                    .overflow_hidden()
                    .whitespace_nowrap()
                    .when(self.text.is_empty(), |d| {
                        d.child(
                            div()
                                .absolute()
                                .left_0()
                                .text_color(rgb(crate::MUTED))
                                .child(self.placeholder.clone()),
                        )
                    })
                    .child(text)
                    .child(
                        canvas(
                            |_, _, _| (),
                            move |b, _, w, _| {
                                if active && selection.is_empty() {
                                    let x = caret
                                        .position_for_index(selection.start)
                                        .map(|p| p.x)
                                        .unwrap_or(b.left());
                                    w.paint_quad(fill(
                                        Bounds::new(
                                            point(x, b.top() + px(1.)),
                                            size(px(1.), px(15.)),
                                        ),
                                        rgb(crate::TEXT),
                                    ));
                                }
                            },
                        )
                        .absolute()
                        .size_full(),
                    ),
            )
            .child(
                canvas(
                    |_, _, _| (),
                    move |b, _, w, cx| {
                        w.handle_input(&focus, ElementInputHandler::new(b, entity), cx)
                    },
                )
                .absolute()
                .size_full(),
            )
    }
}
