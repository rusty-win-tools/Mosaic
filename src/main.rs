#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod board;
mod dashboard;
mod editor;
mod feed;
mod geometry;
mod source;
mod storage;
mod wgc;

use board::{Book, MAX_LAYOUTS};
use dashboard::{Action, Dashboard};
use editor::{Editor, Pictures};
use feed::{Feeds, Targets, Worker};
use geometry::Region;
use pulse_ui::{Latest, Palette, Shell, eframe, egui::*};
use source::Picker;
use std::sync::Arc;
use storage::Storage;

fn main() {
    pulse_ui::run("Mosaic", |cc, shell| App::new(&cc.egui_ctx, shell));
}

#[derive(Clone, Copy)]
enum Edit {
    Create,
    Copy(usize),
    Rename(usize),
}

enum Dialog {
    Pick(Picker),
    Crop(Editor),
    Layout(Edit, String),
    RemoveTile(usize),
    RemoveLayout(usize),
}

struct App {
    shell: Shell,
    storage: Storage,
    dashboard: Dashboard,
    page: usize,
    incoming: Arc<Latest<Feeds>>,
    worker: Result<Worker<()>, String>,
    pictures: Pictures,
    dialog: Option<Dialog>,
}

impl App {
    fn new(ctx: &Context, shell: Shell) -> Self {
        let incoming = Latest::new(ctx);
        let post = incoming.clone();
        let worker = Worker::new(move |_, feeds| post.post(feeds)).map_err(|e| e.to_string());
        let storage = Storage::open(&shell.dir);
        let selected = (!storage.book.current().tiles.is_empty()).then_some(0);
        let mut dashboard = Dashboard::default();
        dashboard.select(selected);
        Self {
            shell,
            storage,
            dashboard,
            page: 0,
            incoming,
            worker,
            pictures: Pictures::default(),
            dialog: None,
        }
    }

    fn switch(&mut self, index: usize) {
        self.storage.book.active = index;
        self.dashboard
            .select((!self.storage.book.current().tiles.is_empty()).then_some(0));
        self.page = 0;
    }

    fn action(&mut self, ctx: &Context, action: Action) {
        let board = self.storage.book.current();
        self.dialog = match action {
            Action::Add => Some(Dialog::Pick(Picker::new(ctx, None))),
            Action::Reconnect(i) => Some(Dialog::Pick(Picker::new(ctx, Some(i)))),
            Action::Crop(i) | Action::Duplicate(i) => {
                let tile = &board.tiles[i];
                let replace = matches!(action, Action::Crop(_)).then_some(i);
                Some(Dialog::Crop(Editor::new(
                    tile.source.clone(),
                    replace,
                    Some(tile),
                )))
            }
            Action::Remove(i) => Some(Dialog::RemoveTile(i)),
            Action::Focus(i) => {
                if !board.tiles[i].source.key.activate() {
                    self.shell
                        .notice("Cannot activate the source. Restore it or reconnect the tile.");
                }
                None
            }
        };
    }

    fn layouts(&mut self, ui: &mut Ui, t: Palette) {
        let book = &self.storage.book;
        let mut switch = None;
        pulse_ui::header(ui, "Layouts", |ui| {
            ui.add_enabled_ui(book.layouts.len() < MAX_LAYOUTS, |ui| {
                if pulse_ui::primary(ui, t, "+ New layout").clicked() {
                    self.dialog = Some(Dialog::Layout(Edit::Create, String::new()));
                }
            });
        });
        ui.label(pulse_ui::small(t, "Saved automatically on this PC. Reconnect closed sources to keep their crops and positions."));
        ScrollArea::vertical().show(ui, |ui| {
            for (i, layout) in book.layouts.iter().enumerate() {
                ui.push_id(i, |ui| {
                    pulse_ui::panel(ui, t, |ui| {
                        ui.horizontal(|ui| {
                            let (r, _) = ui.allocate_exact_size(vec2(88., 56.), Sense::hover());
                            ui.painter().rect_filled(r, 4, t.surface);
                            for tile in &layout.tiles {
                                ui.painter().rect_filled(
                                    tile.place.within(r).shrink(1.),
                                    2,
                                    t.accent,
                                );
                            }
                            ui.vertical(|ui| {
                                ui.set_width((ui.available_width() - 293.).max(100.));
                                ui.add(Label::new(pulse_ui::section(&layout.name)).truncate());
                                let placement = if layout.columns.is_some() {
                                    "Grid"
                                } else {
                                    "Custom"
                                };
                                ui.label(pulse_ui::small(
                                    t,
                                    format!("{} tiles  ·  {placement}", layout.tiles.len()),
                                ));
                            });
                            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                ui.add_enabled_ui(book.layouts.len() > 1, |ui| {
                                    if pulse_ui::glyph_button(ui, "\u{e74d}", "Delete layout")
                                        .clicked()
                                    {
                                        self.dialog = Some(Dialog::RemoveLayout(i));
                                    }
                                });
                                if ui.button("Rename").clicked() {
                                    self.dialog =
                                        Some(Dialog::Layout(Edit::Rename(i), layout.name.clone()));
                                }
                                if ui
                                    .add_enabled(
                                        book.layouts.len() < MAX_LAYOUTS,
                                        Button::new("Copy"),
                                    )
                                    .clicked()
                                {
                                    self.dialog = Some(Dialog::Layout(
                                        Edit::Copy(i),
                                        format!(
                                            "{} copy",
                                            layout.name.chars().take(43).collect::<String>()
                                        ),
                                    ));
                                }
                                if ui
                                    .button(if i == book.active { "Current" } else { "Open" })
                                    .clicked()
                                {
                                    switch = Some(i);
                                }
                            });
                        });
                    });
                });
            }
        });
        if let Some(i) = switch {
            self.switch(i);
        }
    }

    fn show_dialog(&mut self, ctx: &Context) {
        let Some(mut dialog) = self.dialog.take() else {
            return;
        };
        let t = self.shell.t;
        let book = &mut self.storage.book;
        let close = match &mut dialog {
            Dialog::Pick(picker) => {
                let (close, result) = picker.show(ctx, t);
                if let Some(source) = result {
                    let existing = picker.replace.map(|i| &book.current().tiles[i]);
                    self.dialog = Some(Dialog::Crop(Editor::new(source, picker.replace, existing)));
                }
                close
            }
            Dialog::Crop(editor) => {
                let decision = editor.show(ctx, t, &self.pictures);
                if decision == Some(true) {
                    let board = book.current_mut();
                    let tile = editor.tile.clone();
                    let i = if let Some(i) = editor.replace {
                        board.tiles[i] = tile;
                        i
                    } else {
                        board.push(tile)
                    };
                    self.dashboard.select(Some(i));
                }
                decision.is_some()
            }
            Dialog::Layout(kind, name) => {
                let mut open = None;
                let close = edit_layout(ctx, t, book, *kind, name, &mut open);
                if let Some(index) = open {
                    self.switch(index);
                }
                close
            }
            Dialog::RemoveTile(i) => {
                let label = book.current().tiles[*i].label.clone();
                pulse_ui::dialog(ctx, t, "Remove tile?", |ui| {
                    ui.label(format!(
                        "Remove “{label}” from this layout? The source window stays open."
                    ));
                    confirmation(ui, t, || {
                        book.current_mut().remove(*i);
                        self.dashboard.select(None);
                    })
                })
            }
            Dialog::RemoveLayout(i) => pulse_ui::dialog(ctx, t, "Delete layout?", |ui| {
                ui.label(format!(
                    "Delete “{}” and all its tile settings?",
                    book.layouts[*i].name
                ));
                confirmation(ui, t, || {
                    book.layouts.remove(*i);
                    if book.active > *i || book.active == book.layouts.len() {
                        book.active -= 1;
                    }
                    self.dashboard.select(None);
                })
            }),
        };
        if !close {
            self.dialog = Some(dialog);
        }
    }
}

fn confirmation(ui: &mut Ui, t: Palette, remove: impl FnOnce()) -> bool {
    ui.horizontal(|ui| {
        if ui.button("Cancel").clicked() {
            return true;
        }
        if ui.button(RichText::new("Remove").color(t.danger)).clicked() {
            remove();
            return true;
        }
        false
    })
    .inner
}

fn edit_layout(
    ctx: &Context,
    t: Palette,
    book: &mut Book,
    kind: Edit,
    name: &mut String,
    open: &mut Option<usize>,
) -> bool {
    pulse_ui::dialog(ctx, t, "Layout name", |ui| {
        ui.add(
            TextEdit::singleline(name)
                .char_limit(48)
                .desired_width(ui.available_width()),
        );
        let duplicate = book.layouts.iter().enumerate().any(|(i, l)| {
            !matches!(kind, Edit::Rename(n) if n == i) && l.name.eq_ignore_ascii_case(name.trim())
        });
        if duplicate {
            ui.colored_label(t.warning, "Choose a different name.");
        }
        ui.horizontal(|ui| {
            if ui.button("Cancel").clicked() {
                return true;
            }
            if ui
                .add_enabled(!duplicate && !name.trim().is_empty(), Button::new("Save"))
                .clicked()
            {
                let name = name.trim().to_owned();
                match kind {
                    Edit::Rename(i) => {
                        book.layouts[i].name = name;
                        return true;
                    }
                    Edit::Create => book.layouts.push(board::Layout::new(name)),
                    Edit::Copy(i) => book.layouts.push(board::Layout {
                        name,
                        ..book.layouts[i].clone()
                    }),
                }
                *open = Some(book.layouts.len() - 1);
                return true;
            }
            false
        })
        .inner
    })
}

fn guide(ui: &mut Ui, t: Palette) {
    ui.heading("Using Mosaic");
    ScrollArea::vertical().show(ui, |ui| {
        pulse_ui::panel(ui, t, |ui| {
            ui.label(pulse_ui::section("Live regions"));
            ui.label("Add a tile and drag over its source image. Duplicate it for another crop. Drag tiles to move, pull the lower-right grip to resize, or use Grid to arrange them all.");
            ui.label("Double-click to activate the source. Right-click for more actions. Select an obscured tile from the tile list. Reconnect when a window closes.");
            ui.label(pulse_ui::small(t, "Only chosen windows are captured. Protected windows may appear black. Pause stops dashboard capture; editing a tile still previews its selected source."));
        });
        pulse_ui::panel(ui, t, |ui| {
            ui.label(pulse_ui::section("Keyboard"));
            for (keys, action) in [
                ("Ctrl+N / Ctrl+D", "Add a tile / duplicate the selection"),
                ("Ctrl+G", "Automatic grid"),
                ("Arrows / Shift+Arrows", "Move / resize the selected tile"),
                ("Enter / Delete", "Edit / remove the selected tile"),
                ("Ctrl+B / Esc", "Toggle the sidebar / dismiss a dialog"),
            ] {
                pulse_ui::property(ui, t, keys, action);
            }
        });
    });
}

impl eframe::App for App {
    fn update(&mut self, ctx: &Context, _: &mut eframe::Frame) {
        if let Some(feeds) = self.incoming.take() {
            self.pictures.update(ctx, feeds);
        }
        self.shell.nav(
            ctx,
            &mut self.page,
            &[
                ("\u{e80a}", "Dashboard"),
                ("\u{e8a9}", "Layouts"),
                ("\u{e897}", "Guide"),
            ],
            "Ctrl+N   Add tile\nCtrl+G   Arrange grid",
        );
        let t = self.shell.t;
        pulse_ui::body(t).show(ctx, |ui| {
            self.storage.banner(ui, t);
            if let Err(error) = &self.worker {
                ui.colored_label(t.danger, format!("Capture worker unavailable: {error}"));
            }
            match self.page {
                0 => {
                    if let Some(action) = self.dashboard.show(
                        ui,
                        t,
                        &mut self.storage.book,
                        &self.pictures,
                        self.dialog.is_none(),
                    ) {
                        self.action(ctx, action);
                    }
                }
                1 => self.layouts(ui, t),
                _ => guide(ui, t),
            }
        });
        self.show_dialog(ctx);
        if let Ok(worker) = &mut self.worker {
            let mut targets = Targets::new();
            if self.page == 0 && !self.dashboard.paused {
                targets.extend(
                    self.storage
                        .book
                        .current()
                        .tiles
                        .iter()
                        .map(|tile| (tile.source.key, tile.crop)),
                );
            }
            if let Some(Dialog::Crop(editor)) = &self.dialog {
                targets.push((editor.tile.source.key, Region::FULL));
            }
            worker.submit((), targets);
        }
        self.storage.autosave(ctx);
        self.shell.finish(ctx);
    }
}
