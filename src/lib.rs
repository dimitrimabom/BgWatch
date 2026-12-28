//! Le « cerveau » de BgWatch : la logique pure, sans fenêtre, testée.

pub mod brain;
pub mod claude_cli;
pub mod mcp;
pub mod phone;
pub mod trayicon;
pub mod updater;

#[cfg(windows)]
pub mod live;
#[cfg(windows)]
pub mod winproc;
pub mod winui;
