fn main() {
    slint_build::compile("ui/panel.slint").unwrap();
    // Icône et informations de version de BgWatch.exe (Windows seulement).
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("windows") {
        let mut res = winresource::WindowsResource::new();
        res.set_icon("assets/BgWatch.ico");
        res.set("ProductName", "BgWatch");
        res.set("FileDescription", "BgWatch");
        res.set("CompanyName", "altplus");
        res.set("LegalCopyright", "© 2026 altplus");
        res.set("OriginalFilename", "BgWatch.exe");
        if let Err(e) = res.compile() {
            println!("cargo:warning=ressources Windows non ajoutées : {e}");
        }
    }
}
