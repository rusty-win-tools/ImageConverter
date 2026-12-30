#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use imageconverter as engine;

mod options;
mod queue;
mod workspace;

fn main() {
    pulse_ui::run("ImageConverter", |_, shell| workspace::App::new(shell));
}
