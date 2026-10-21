//! Read-only discovery of the owner's existing OneOCR cache or Snipping Tool.

use anyhow::{Context, Result, bail, ensure};
use serde::Deserialize;
use std::{
    fs,
    io::{Read, Seek, SeekFrom},
    path::{Path, PathBuf},
};

const REQUIRED_FILES: [&str; 3] = ["oneocr.dll", "oneocr.onemodel", "onnxruntime.dll"];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RuntimeSource {
    ActiveCache,
    InstalledSnippingTool,
}

/// Both DLLs have passed x64 PE and valid Microsoft Authenticode checks.
#[derive(Debug, Clone)]
pub struct Runtime {
    pub directory: PathBuf,
    pub version: String,
    pub architecture: String,
    pub source: RuntimeSource,
    /// Original package path recorded by the legacy installer, when available.
    pub package_source: Option<PathBuf>,
}

#[derive(Deserialize)]
struct Active {
    version: String,
    architecture: Option<String>,
    source: Option<PathBuf>,
}

#[derive(Deserialize)]
struct Package {
    path: PathBuf,
    version: String,
    arch: String,
}

#[derive(Deserialize)]
struct Signatures {
    #[serde(rename = "aStatus")]
    a_status: String,
    #[serde(rename = "bStatus")]
    b_status: String,
    #[serde(rename = "aSigner")]
    a_signer: Option<String>,
    #[serde(rename = "bSigner")]
    b_signer: Option<String>,
}

/// Find an existing runtime without copying artifacts or changing active.json.
/// Invalid selected caches fail explicitly; only an absent active.json falls back
/// to the installed package. This keeps a damaged selected version visible.
pub fn discover() -> Result<Runtime> {
    discover_cancellable(|| false)
}

pub fn discover_cancellable(cancelled: impl Fn() -> bool) -> Result<Runtime> {
    if cancelled() {
        return Err(std::io::Error::new(
            std::io::ErrorKind::Interrupted,
            "Windows OneOCR discovery cancelled",
        )
        .into());
    }
    #[cfg(not(windows))]
    bail!("Windows OneOCR is available only on Windows");
    #[cfg(windows)]
    {
        let local = std::env::var_os("LOCALAPPDATA")
            .filter(|value| !value.is_empty())
            .map(PathBuf::from)
            .or_else(|| {
                std::env::var_os("USERPROFILE")
                    .map(|profile| PathBuf::from(profile).join("AppData/Local"))
            })
            .context("OneOCR cache location unavailable: LOCALAPPDATA/USERPROFILE missing")?;
        discover_at(
            &local.join("Moxzk/models/ocr/oneocr"),
            |script, directory| powershell(script, directory, &cancelled),
        )
    }
}

fn discover_at(
    root: &Path,
    run: impl Fn(&str, Option<&Path>) -> Result<Vec<u8>>,
) -> Result<Runtime> {
    let active = root.join("active.json");
    let runtime = match fs::metadata(&active) {
        Ok(metadata) => {
            ensure!(
                metadata.len() <= 65536,
                "invalid OneOCR active.json: exceeds 64 KiB"
            );
            let config: Active = serde_json::from_slice(&fs::read(&active)?)
                .context("invalid OneOCR active.json")?;
            validate_version(&config.version)?;
            if let Some(architecture) = &config.architecture {
                validate_architecture(architecture)?;
            }
            Runtime {
                directory: root.join(&config.version),
                version: config.version,
                architecture: "X64".into(),
                source: RuntimeSource::ActiveCache,
                package_source: config.source,
            }
        }
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
            let output = run(
                "$p=Get-AppxPackage Microsoft.ScreenSketch | Sort-Object Version -Descending | Select-Object -First 1; if($p){[pscustomobject]@{path=(Join-Path $p.InstallLocation 'SnippingTool');version=$p.Version.ToString();arch=$p.Architecture.ToString()} | ConvertTo-Json -Compress}",
                None,
            )?;
            ensure!(
                !output.iter().all(u8::is_ascii_whitespace),
                "OneOCR missing: Snipping Tool is not installed"
            );
            let package: Package = serde_json::from_slice(&output)
                .context("invalid Snipping Tool package information")?;
            validate_version(&package.version)?;
            validate_architecture(&package.arch)?;
            ensure!(
                package.path.is_absolute(),
                "invalid Snipping Tool package path"
            );
            Runtime {
                package_source: Some(package.path.clone()),
                directory: package.path,
                version: package.version,
                architecture: "X64".into(),
                source: RuntimeSource::InstalledSnippingTool,
            }
        }
        Err(error) => return Err(error).context("cannot inspect OneOCR active.json"),
    };
    validate_files(&runtime.directory)?;
    let output = run(
        "Import-Module Microsoft.PowerShell.Security; $a=Get-AuthenticodeSignature -LiteralPath (Join-Path $env:MOXZK_ONEOCR_DIRECTORY 'oneocr.dll'); $b=Get-AuthenticodeSignature -LiteralPath (Join-Path $env:MOXZK_ONEOCR_DIRECTORY 'onnxruntime.dll'); [pscustomobject]@{aStatus=$a.Status.ToString();bStatus=$b.Status.ToString();aSigner=$a.SignerCertificate.Subject;bSigner=$b.SignerCertificate.Subject} | ConvertTo-Json -Compress",
        Some(&runtime.directory),
    )?;
    validate_signatures(&output)?;
    Ok(runtime)
}

fn validate_version(version: &str) -> Result<()> {
    let components: Vec<_> = version.split('.').collect();
    ensure!(
        components.len() == 4
            && components.iter().all(|part| !part.is_empty()
                && part.bytes().all(|byte| byte.is_ascii_digit())
                && part.parse::<u16>().is_ok()),
        "invalid OneOCR version: {version}"
    );
    Ok(())
}

fn validate_architecture(architecture: &str) -> Result<()> {
    ensure!(
        architecture.eq_ignore_ascii_case("X64") || architecture.eq_ignore_ascii_case("AMD64"),
        "unsupported OneOCR architecture: {architecture}; x64 is required"
    );
    Ok(())
}

fn validate_files(directory: &Path) -> Result<()> {
    for name in REQUIRED_FILES {
        let path = directory.join(name);
        let metadata = fs::metadata(&path).with_context(|| {
            format!(
                "OneOCR incomplete: missing or unreadable {}",
                path.display()
            )
        })?;
        ensure!(
            metadata.is_file() && metadata.len() > 0,
            "OneOCR incomplete: {} is empty or not a file",
            path.display()
        );
        if name.ends_with(".dll") {
            validate_pe_x64(&path)
                .with_context(|| format!("invalid OneOCR DLL {}", path.display()))?;
        }
    }
    Ok(())
}

fn validate_pe_x64(path: &Path) -> Result<()> {
    let mut file = fs::File::open(path)?;
    let mut dos = [0u8; 64];
    file.read_exact(&mut dos)
        .context("truncated PE DOS header")?;
    ensure!(&dos[..2] == b"MZ", "missing PE DOS signature");
    let offset = u32::from_le_bytes([dos[60], dos[61], dos[62], dos[63]]);
    ensure!(offset >= 64, "invalid PE header offset");
    file.seek(SeekFrom::Start(u64::from(offset)))?;
    let mut header = [0u8; 6];
    file.read_exact(&mut header)
        .context("truncated PE header")?;
    ensure!(&header[..4] == b"PE\0\0", "missing PE signature");
    let machine = u16::from_le_bytes([header[4], header[5]]);
    ensure!(
        machine == 0x8664,
        "unsupported OneOCR DLL architecture 0x{machine:04x}; x64 is required"
    );
    Ok(())
}

fn validate_signatures(output: &[u8]) -> Result<()> {
    let signatures: Signatures =
        serde_json::from_slice(output).context("invalid OneOCR Authenticode response")?;
    ensure!(
        signatures.a_status == "Valid"
            && signatures.b_status == "Valid"
            && signatures
                .a_signer
                .as_deref()
                .is_some_and(|s| s.contains("Microsoft Corporation"))
            && signatures
                .b_signer
                .as_deref()
                .is_some_and(|s| s.contains("Microsoft Corporation")),
        "OneOCR DLL signatures are not valid Microsoft signatures"
    );
    Ok(())
}

#[cfg(windows)]
fn powershell(
    script: &str,
    directory: Option<&Path>,
    cancelled: &dyn Fn() -> bool,
) -> Result<Vec<u8>> {
    use crate::process::{Outcome, Worker};
    use std::{ffi::OsStr, time::Duration};
    let windows = std::env::var_os("SystemRoot").context("Windows SystemRoot is unavailable")?;
    let executable = PathBuf::from(windows).join("System32/WindowsPowerShell/v1.0/powershell.exe");
    let temporary = tempfile::Builder::new()
        .prefix("moxzk-oneocr-discovery-")
        .tempdir()?;
    let output = temporary.path().join("result.json");
    let failure = temporary.path().join("error.txt");
    let literal = |path: &Path| -> Result<String> {
        Ok(format!(
            "'{}'",
            path.to_str()
                .context("OneOCR discovery path is not Unicode")?
                .replace('\'', "''")
        ))
    };
    let set_directory = match directory {
        Some(path) => format!("$env:MOXZK_ONEOCR_DIRECTORY={};", literal(path)?),
        None => "$env:MOXZK_ONEOCR_DIRECTORY=$null;".into(),
    };
    let command = format!(
        "$ErrorActionPreference='Stop'; try {{ $env:PSModulePath=Join-Path $env:SystemRoot 'System32\\WindowsPowerShell\\v1.0\\Modules'; {set_directory} $moxzkRuntimeJson=& {{ {script} }}; [IO.File]::WriteAllText({}, ($moxzkRuntimeJson | Out-String), [Text.UTF8Encoding]::new($false)) }} catch {{ [IO.File]::WriteAllText({}, ($_ | Out-String), [Text.UTF8Encoding]::new($false)); exit 1 }}",
        literal(&output)?,
        literal(&failure)?
    );
    let child = Worker::start(
        &executable,
        &[
            OsStr::new("-NoLogo"),
            OsStr::new("-NoProfile"),
            OsStr::new("-NonInteractive"),
            OsStr::new("-Command"),
            OsStr::new(&command),
        ],
    )?;
    match child.wait(Duration::from_secs(15), cancelled)? {
        Outcome::Completed => {}
        Outcome::Cancelled => {
            return Err(std::io::Error::new(
                std::io::ErrorKind::Interrupted,
                "Windows OneOCR discovery cancelled",
            )
            .into());
        }
        Outcome::TimedOut => bail!("Windows OneOCR discovery timed out after 15 seconds"),
        Outcome::Failed(code) => {
            let detail = if failure.is_file() && fs::metadata(&failure)?.len() <= 65536 {
                fs::read_to_string(&failure)?
            } else {
                "No bounded diagnostic was produced".into()
            };
            bail!(
                "Windows OneOCR discovery failed: 0x{code:08x}: {}",
                detail.trim()
            );
        }
    }
    ensure!(
        fs::metadata(&output)?.len() <= 65536,
        "OneOCR discovery response exceeds 64 KiB"
    );
    Ok(fs::read(output)?)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cancelled_discovery_exits_before_cache_or_powershell_access() -> Result<()> {
        let error = discover_cancellable(|| true)
            .err()
            .context("cancelled discovery succeeded")?;
        assert_eq!(
            error
                .downcast_ref::<std::io::Error>()
                .map(std::io::Error::kind),
            Some(std::io::ErrorKind::Interrupted)
        );
        Ok(())
    }

    const TRUSTED: &[u8] = br#"{"aStatus":"Valid","bStatus":"Valid","aSigner":"CN=Microsoft Corporation","bSigner":"CN=Microsoft Corporation"}"#;

    fn fixture() -> Result<PathBuf> {
        let directory = std::env::temp_dir().join(format!(
            "moxzk-oneocr-runtime-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)?
                .as_nanos()
        ));
        fs::create_dir_all(&directory)?;
        Ok(directory)
    }

    fn runtime_files(directory: &Path) -> Result<()> {
        fs::create_dir_all(directory)?;
        let mut pe = vec![0u8; 70];
        pe[..2].copy_from_slice(b"MZ");
        pe[60..64].copy_from_slice(&64u32.to_le_bytes());
        pe[64..68].copy_from_slice(b"PE\0\0");
        pe[68..70].copy_from_slice(&0x8664u16.to_le_bytes());
        fs::write(directory.join("oneocr.dll"), &pe)?;
        fs::write(directory.join("onnxruntime.dll"), &pe)?;
        fs::write(directory.join("oneocr.onemodel"), b"fixture")?;
        Ok(())
    }

    #[test]
    fn selected_cache_uses_legacy_metadata_and_validates_signatures() -> Result<()> {
        let root = fixture()?;
        runtime_files(&root.join("11.2607.23.0"))?;
        fs::write(root.join("active.json"), br#"{"version":"11.2607.23.0","architecture":"X64","source":"C:\\WindowsApps\\SnippingTool","future":true}"#)?;
        let runtime = discover_at(&root, |_, directory| {
            ensure!(
                directory == Some(root.join("11.2607.23.0").as_path()),
                "cache not selected"
            );
            Ok(TRUSTED.to_vec())
        })?;
        assert_eq!(runtime.source, RuntimeSource::ActiveCache);
        assert_eq!(runtime.version, "11.2607.23.0");
        fs::write(root.join("active.json"), br#"{"version":"11.2607.23.0"}"#)?;
        let minimal = discover_at(&root, |_, _| Ok(TRUSTED.to_vec()))?;
        assert!(minimal.package_source.is_none());
        fs::remove_dir_all(root)?;
        Ok(())
    }

    #[test]
    fn absent_cache_discovers_installed_package() -> Result<()> {
        let root = fixture()?;
        let directory = root.join("SnippingTool");
        runtime_files(&directory)?;
        let runtime = discover_at(&root, |_, candidate| {
            if candidate.is_some() {
                return Ok(TRUSTED.to_vec());
            }
            Ok(serde_json::to_vec(
                &serde_json::json!({"path":directory,"version":"11.2607.23.0","arch":"AMD64"}),
            )?)
        })?;
        assert_eq!(runtime.source, RuntimeSource::InstalledSnippingTool);
        fs::remove_dir_all(root)?;
        Ok(())
    }

    #[test]
    fn discovery_rejects_missing_invalid_or_wrong_arch_package() -> Result<()> {
        let root = fixture()?;
        for output in [
            b"".as_slice(),
            b"garbage",
            br#"{"path":"relative","version":"1.2.3.4","arch":"ARM64"}"#,
            br#"{"path":"relative","version":"1.2.3.4","arch":"X64"}"#,
        ] {
            assert!(discover_at(&root, |_, _| Ok(output.to_vec())).is_err());
        }
        fs::remove_dir_all(root)?;
        Ok(())
    }

    #[test]
    fn selected_cache_rejects_traversal_and_does_not_fall_back() -> Result<()> {
        let root = fixture()?;
        for config in [
            br#"{"version":"../escape"}"#.as_slice(),
            br#"{"version":"1.2.3.4","architecture":"ARM64"}"#,
            b"null",
        ] {
            fs::write(root.join("active.json"), config)?;
            let invoked = std::cell::Cell::new(false);
            assert!(
                discover_at(&root, |_, _| {
                    invoked.set(true);
                    bail!("must not invoke package discovery")
                })
                .is_err()
            );
            assert!(!invoked.get());
        }
        fs::remove_dir_all(root)?;
        Ok(())
    }

    #[test]
    fn files_reject_missing_empty_and_wrong_architecture() -> Result<()> {
        let root = fixture()?;
        assert!(validate_files(&root).is_err());
        runtime_files(&root)?;
        validate_files(&root)?;
        fs::write(root.join("oneocr.onemodel"), [])?;
        assert!(validate_files(&root).is_err());
        runtime_files(&root)?;
        let path = root.join("oneocr.dll");
        let mut pe = fs::read(&path)?;
        pe[68..70].copy_from_slice(&0xaa64u16.to_le_bytes());
        fs::write(&path, pe)?;
        assert!(validate_files(&root).is_err());
        fs::remove_dir_all(root)?;
        Ok(())
    }

    #[test]
    fn signatures_reject_unsigned_foreign_and_malformed_responses() -> Result<()> {
        validate_signatures(TRUSTED)?;
        for output in [br#"{"aStatus":"NotSigned","bStatus":"Valid","aSigner":null,"bSigner":"Microsoft Corporation"}"#.as_slice(), br#"{"aStatus":"Valid","bStatus":"Valid","aSigner":"Other Corp","bSigner":"Microsoft Corporation"}"#, b"{}", b"[]"] {
            assert!(validate_signatures(output).is_err());
        }
        Ok(())
    }
}
