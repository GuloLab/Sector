fn main() {
    #[cfg(target_os = "windows")]
    {
        let mut res = winresource::WindowsResource::new();
        res.set_icon("../../src/Sector.App/app.ico");
        res.set_manifest_file("../../src/Sector.App/app.manifest");
        res.set("ProductName", "Sector");
        res.set("FileDescription", "Sector");
        res.set("InternalName", "Sector");
        res.set("OriginalFilename", "Sector.exe");
        res.set("LegalCopyright", "GPL-3.0-only");
        res.compile().expect("failed to compile Windows resources");
    }
}
