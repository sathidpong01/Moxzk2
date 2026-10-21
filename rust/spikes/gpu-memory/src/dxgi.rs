//! The only unsafe boundary: generated DXGI calls, with COM ownership kept here.
use serde::Serialize;

#[derive(Clone, Copy, Debug, Serialize, PartialEq)]
pub struct Luid {
    pub low: u32,
    pub high: i32,
}

#[derive(Debug, Serialize)]
pub struct Descriptor {
    pub luid: Luid,
    pub description: String,
    pub vendor_id: u32,
    pub device_id: u32,
    pub subsystem_id: u32,
    pub revision: u32,
    pub flags: u32,
    pub dedicated_video_capacity_bytes: u64,
    pub dedicated_system_capacity_bytes: u64,
    pub shared_system_capacity_bytes: u64,
}

#[derive(Debug, Serialize)]
pub struct Memory {
    pub budget: u64,
    pub current_usage: u64,
    pub available_for_reservation: u64,
    pub current_reservation: u64,
}

#[cfg(windows)]
mod platform {
    use super::*;
    use windows::{
        Win32::Graphics::Dxgi::{
            CreateDXGIFactory1, DXGI_ERROR_NOT_FOUND, DXGI_MEMORY_SEGMENT_GROUP_LOCAL,
            DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL, DXGI_QUERY_VIDEO_MEMORY_INFO, IDXGIAdapter3,
            IDXGIFactory1,
        },
        core::Interface,
    };

    pub struct Adapter {
        pub descriptor: Descriptor,
        handle: Option<IDXGIAdapter3>,
    }

    pub fn enumerate() -> (Vec<Adapter>, Vec<String>) {
        // SAFETY: generated factory wrapper supplies the matching IID and owns its COM result.
        let factory = match unsafe { CreateDXGIFactory1::<IDXGIFactory1>() } {
            Ok(factory) => factory,
            Err(error) => return (vec![], vec![format!("CreateDXGIFactory1: {error:?}")]),
        };
        let mut adapters = vec![];
        let mut errors = vec![];
        for index in 0..u32::MAX {
            // SAFETY: live owned factory; generated wrapper owns the returned adapter reference.
            let adapter = match unsafe { factory.EnumAdapters1(index) } {
                Ok(adapter) => adapter,
                Err(error) if error.code() == DXGI_ERROR_NOT_FOUND => break,
                Err(error) => {
                    errors.push(format!("EnumAdapters1({index}): {error:?}"));
                    break;
                }
            };
            // SAFETY: live owned adapter; generated wrapper initializes writable descriptor storage.
            let descriptor = match unsafe { adapter.GetDesc1() } {
                Ok(descriptor) => descriptor,
                Err(error) => {
                    errors.push(format!("GetDesc1({index}): {error:?}"));
                    continue;
                }
            };
            let handle = match adapter.cast::<IDXGIAdapter3>() {
                Ok(handle) => Some(handle),
                Err(error) => {
                    errors.push(format!(
                        "IDXGIAdapter3({index}, {:?}): {error:?}",
                        descriptor.AdapterLuid
                    ));
                    None
                }
            };
            let length = descriptor
                .Description
                .iter()
                .position(|value| *value == 0)
                .unwrap_or(descriptor.Description.len());
            adapters.push(Adapter {
                descriptor: Descriptor {
                    luid: Luid {
                        low: descriptor.AdapterLuid.LowPart,
                        high: descriptor.AdapterLuid.HighPart,
                    },
                    description: String::from_utf16_lossy(&descriptor.Description[..length]),
                    vendor_id: descriptor.VendorId,
                    device_id: descriptor.DeviceId,
                    subsystem_id: descriptor.SubSysId,
                    revision: descriptor.Revision,
                    flags: descriptor.Flags,
                    dedicated_video_capacity_bytes: descriptor.DedicatedVideoMemory as u64,
                    dedicated_system_capacity_bytes: descriptor.DedicatedSystemMemory as u64,
                    shared_system_capacity_bytes: descriptor.SharedSystemMemory as u64,
                },
                handle,
            });
        }
        if adapters.is_empty() {
            errors.push("No queryable DXGI adapters; no zero-usage inference".into());
        }
        (adapters, errors)
    }

    impl Adapter {
        pub fn query(&self, local: bool) -> Result<Memory, String> {
            let segment = if local {
                DXGI_MEMORY_SEGMENT_GROUP_LOCAL
            } else {
                DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL
            };
            let mut memory = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
            let handle = self
                .handle
                .as_ref()
                .ok_or("IDXGIAdapter3 unavailable for this adapter")?;
            // SAFETY: live owned adapter; node zero is explicit; output is initialized, writable,
            // correctly aligned and remains alive throughout this synchronous generated call.
            unsafe { handle.QueryVideoMemoryInfo(0, segment, &mut memory) }
                .map_err(|error| format!("QueryVideoMemoryInfo: {error:?}"))?;
            Ok(Memory {
                budget: memory.Budget,
                current_usage: memory.CurrentUsage,
                available_for_reservation: memory.AvailableForReservation,
                current_reservation: memory.CurrentReservation,
            })
        }
    }
}

#[cfg(not(windows))]
mod platform {
    use super::*;
    pub struct Adapter {
        pub descriptor: Descriptor,
    }
    pub fn enumerate() -> (Vec<Adapter>, Vec<String>) {
        (vec![], vec!["DXGI observations require Windows".into()])
    }
    impl Adapter {
        pub fn query(&self, _local: bool) -> Result<Memory, String> {
            Err("DXGI observations require Windows".into())
        }
    }
}

pub use platform::enumerate;
