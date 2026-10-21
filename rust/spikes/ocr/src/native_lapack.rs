//! Probe-only explicit OpenBLAS ILP64 DLL; no search, download, or fallback.
use anyhow::{Result, ensure};
use libloading::Library;
use nalgebra::{Matrix3, SMatrix, SVector};
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::{ffi::CStr, path::Path};
const PINNED_SHA256: &str = "ed4f167a5330424524f45258e7ca2c8d7f03c0cba1f30ee4985553ac1f88ecf8";
#[derive(Serialize)]
pub struct Identity {
    path: String,
    sha256: String,
    config: String,
}
type Gesv = unsafe extern "C" fn(
    *const i64,
    *const i64,
    *mut f64,
    *const i64,
    *mut i64,
    *mut f64,
    *const i64,
    *mut i64,
);
pub struct Lapack {
    library: Library,
    pub identity: Identity,
}
impl Lapack {
    pub fn load(path: &Path) -> Result<Self> {
        ensure!(
            path.is_absolute() && path.is_file(),
            "explicit existing LAPACK DLL required"
        );
        ensure!(
            std::fs::metadata(path)?.len() <= 128 * 1024 * 1024,
            "LAPACK DLL exceeds 128MiB"
        );
        let hash = format!("{:x}", Sha256::digest(std::fs::read(path)?));
        ensure!(hash == PINNED_SHA256, "unverified LAPACK artifact hash");
        // The probe's fixed symbols and ILP64 ABI are verified against the pinned DLL exports.
        let library = unsafe { Library::new(path)? };
        let description = unsafe {
            let config = library.get::<unsafe extern "C" fn() -> *const std::ffi::c_char>(
                b"scipy_openblas_get_config64_\0",
            )?;
            let pointer = config();
            ensure!(!pointer.is_null(), "missing LAPACK config");
            let description = CStr::from_ptr(pointer).to_str()?.to_owned();
            ensure!(
                description.contains("USE64BITINT") && description.contains("0.3.34.106.0"),
                "LAPACK ILP64 ABI required"
            );
            library.get::<unsafe extern "C" fn(i32)>(b"scipy_openblas_set_num_threads64_\0")?(1);
            ensure!(
                library
                    .get::<unsafe extern "C" fn() -> i32>(b"scipy_openblas_get_num_threads64_\0")?(
                ) == 1,
                "LAPACK thread cap failed"
            );
            library.get::<Gesv>(b"scipy_dgesv64_\0")?;
            description
        };
        Ok(Self {
            library,
            identity: Identity {
                path: path.display().to_string(),
                sha256: hash,
                config: description,
            },
        })
    }
    fn solve(&self, n: i64, rhs: i64, a: &mut [f64], b: &mut [f64]) -> Result<bool> {
        ensure!(
            (n == 8 && rhs == 1) || (n == 3 && rhs == 3),
            "bounded LAPACK solve required"
        );
        ensure!(
            a.len() == (n * n) as usize && b.len() == (n * rhs) as usize,
            "LAPACK matrix shape mismatch"
        );
        let mut pivots = vec![0i64; n as usize];
        let mut info = 0i64;
        // All buffers have exactly the column-major dimensions supplied to DGESV.
        unsafe {
            self.library.get::<Gesv>(b"scipy_dgesv64_\0")?(
                &n,
                &rhs,
                a.as_mut_ptr(),
                &n,
                pivots.as_mut_ptr(),
                b.as_mut_ptr(),
                &n,
                &mut info,
            );
        }
        ensure!(
            info >= 0,
            "LAPACK rejected bounded matrix arguments: {info}"
        );
        Ok(info == 0)
    }
    pub fn inverse(
        &self,
        mut a: SMatrix<f64, 8, 8>,
        mut b: SVector<f64, 8>,
    ) -> Result<Option<Matrix3<f64>>> {
        if !self.solve(8, 1, a.as_mut_slice(), b.as_mut_slice())? {
            return Ok(None);
        }
        let mut matrix = Matrix3::new(b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7], 1.);
        let mut identity = Matrix3::identity();
        if !self.solve(3, 3, matrix.as_mut_slice(), identity.as_mut_slice())? {
            return Ok(None);
        }
        Ok(Some(identity))
    }
}
