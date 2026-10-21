fn main() {
    println!("cargo:rerun-if-env-changed=MOXZK_QT_BRIDGE_DIR");
    if let Some(path) = std::env::var_os("MOXZK_QT_BRIDGE_DIR") {
        println!("cargo:rustc-link-search=native={}", path.to_string_lossy());
        println!("cargo:rustc-link-lib=dylib=moxzk_qt_text");
    } else {
        panic!("set MOXZK_QT_BRIDGE_DIR to the built native bridge directory");
    }
}
