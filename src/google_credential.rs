use crate::document::Result;
#[cfg(windows)]
use crate::google::valid_key;

pub const GOOGLE: &str = "Moxzk.Rust.GoogleApi";

#[cfg(windows)]
pub fn read(target: &str) -> Result<Option<String>> {
    use std::{io, ptr};
    use windows_sys::Win32::{
        Foundation::ERROR_NOT_FOUND,
        Security::Credentials::{CRED_TYPE_GENERIC, CREDENTIALW, CredFree, CredReadW},
    };

    let name: Vec<_> = target.encode_utf16().chain([0]).collect();
    let mut pointer: *mut CREDENTIALW = ptr::null_mut();
    // Windows allocates this record and all referenced buffers until CredFree.
    if unsafe { CredReadW(name.as_ptr(), CRED_TYPE_GENERIC, 0, &mut pointer) } == 0 {
        let error = io::Error::last_os_error();
        return if error.raw_os_error() == Some(ERROR_NOT_FOUND as i32) {
            Ok(None)
        } else {
            Err("อ่าน Google API key จาก Windows Credential Manager ไม่สำเร็จ".into())
        };
    }
    if pointer.is_null() {
        return Err("Windows ส่งข้อมูล API key ไม่ครบ".into());
    }
    let record = unsafe { &*pointer };
    let result = if (1..=1024).contains(&record.CredentialBlobSize)
        && !record.CredentialBlob.is_null()
    {
        let bytes = unsafe {
            std::slice::from_raw_parts(record.CredentialBlob, record.CredentialBlobSize as usize)
        };
        std::str::from_utf8(bytes)
            .ok()
            .filter(|key| valid_key(key))
            .map(str::to_owned)
    } else {
        None
    };
    unsafe {
        CredFree(pointer.cast());
    }
    Ok(Some(result.ok_or("Google API key ที่เก็บไว้ไม่ถูกต้อง")?))
}

#[cfg(windows)]
pub fn write(target: &str, key: Option<&str>) -> Result<()> {
    use std::io;
    use windows_sys::Win32::{
        Foundation::ERROR_NOT_FOUND,
        Security::Credentials::{
            CRED_PERSIST_LOCAL_MACHINE, CRED_TYPE_GENERIC, CREDENTIALW, CredDeleteW, CredWriteW,
        },
    };
    let mut name: Vec<_> = target.encode_utf16().chain([0]).collect();
    let Some(key) = key else {
        let result = unsafe { CredDeleteW(name.as_ptr(), CRED_TYPE_GENERIC, 0) };
        if result != 0 || io::Error::last_os_error().raw_os_error() == Some(ERROR_NOT_FOUND as i32)
        {
            return Ok(());
        }
        return Err("ลบ Google API key จาก Windows Credential Manager ไม่สำเร็จ".into());
    };
    if !valid_key(key) {
        return Err("Google API key มีรูปแบบไม่ถูกต้อง".into());
    }
    let mut user: Vec<_> = "Google Gemini API".encode_utf16().chain([0]).collect();
    let record = CREDENTIALW {
        Type: CRED_TYPE_GENERIC,
        TargetName: name.as_mut_ptr(),
        CredentialBlobSize: key.len() as u32,
        CredentialBlob: key.as_ptr().cast_mut(),
        Persist: CRED_PERSIST_LOCAL_MACHINE,
        UserName: user.as_mut_ptr(),
        ..Default::default()
    };
    // CredWriteW copies these borrowed buffers before returning.
    if unsafe { CredWriteW(&record, 0) } == 0 {
        return Err("บันทึก Google API key ใน Windows Credential Manager ไม่สำเร็จ".into());
    }
    Ok(())
}

#[cfg(not(windows))]
pub fn read(_: &str) -> Result<Option<String>> {
    Ok(None)
}

#[cfg(not(windows))]
pub fn write(_: &str, _: Option<&str>) -> Result<()> {
    Err("การเก็บ Google API key รองรับ Windows".into())
}

#[cfg(all(windows, test))]
mod tests {
    use super::*;

    #[test]
    fn credential_round_trip_uses_a_throwaway_windows_target() -> Result<()> {
        let target = format!("Moxzk.Rust.Test.{}", uuid::Uuid::new_v4());
        let result = (|| {
            assert!(read(&target)?.is_none());
            write(&target, Some("mock-credential"))?;
            if read(&target)?.as_deref() != Some("mock-credential") {
                return Err("test credential did not round-trip".into());
            }
            Ok(())
        })();
        write(&target, None)?;
        assert!(read(&target)?.is_none());
        result
    }
}
