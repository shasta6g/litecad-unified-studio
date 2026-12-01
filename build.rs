fn main() {
    #[cfg(target_os = "windows")]
    {
        if std::path::Path::new("assets/infinicad.ico").exists() {
            let mut res = winres::WindowsResource::new();
            res.set_icon("assets/infinicad.ico");
            res.set("ProductName", "InfiniCAD");
            res.set("FileDescription", "InfiniCAD — Pure Rust Unified CAD, Drafting, Slicing & BOM Suite");
            let _ = res.compile();
        }
    }
}
