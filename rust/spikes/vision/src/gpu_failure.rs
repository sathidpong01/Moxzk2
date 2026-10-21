//! Conservative CPU-retry classification for native ONNX Runtime GPU failures.

use ort::error::ErrorCode;

/// Whether a native GPU failure has a known signature suitable for one fresh CPU attempt.
/// Unknown failures, host allocation failures and cancellation are never classified here.
pub fn recoverable_gpu_failure(error: &anyhow::Error) -> bool {
    if error.is::<crate::Cancelled>() || error.chain().any(|source| source.is::<crate::Cancelled>())
    {
        return false;
    }
    let Some(native) = error
        .chain()
        .find_map(|source| source.downcast_ref::<ort::Error>())
    else {
        return false;
    };
    if !matches!(
        native.code(),
        ErrorCode::GenericFailure
            | ErrorCode::RuntimeException
            | ErrorCode::ExecutionProviderFailure
    ) {
        return false;
    }
    let message = native.message().replace('\\', "/").to_ascii_lowercase();
    // ORT cuda_call.cc includes the native status and source path; plain OOM may be host memory.
    let cuda_oom = message.contains("cuda failure 2: out of memory ; gpu=")
        && message.contains("; file=")
        && message.contains("providers/cuda/")
        && message.contains("; expr=cudamalloc(");
    // ORT's DML GPU readback converts these device HRESULTs into a native FAIL status.
    let dml_device = message.contains("dml gpu readback failed with hresult 0x887a0005:")
        || message.contains("dml gpu readback failed with hresult 0x887a0007:");
    cuda_oom || dml_device
}

#[cfg(test)]
mod tests {
    use super::*;

    const CUDA_OOM: &str = "CUDA failure 2: out of memory ; GPU=0 ; hostname=fixture ; file=C:\\onnxruntime\\core\\providers\\cuda\\cuda_allocator.cc ; line=42 ; expr=cudaMalloc(&p, size);";
    const DML_REMOVED: &str = "DML GPU readback failed with HRESULT 0x887A0005: device removed";
    const DML_RESET: &str = "DML GPU readback failed with HRESULT 0x887A0007: device reset";

    fn native(code: ErrorCode, message: &str) -> anyhow::Error {
        ort::Error::new_with_code(code, message).into()
    }

    #[test]
    fn native_gpu_signatures_survive_context() {
        for code in [
            ErrorCode::GenericFailure,
            ErrorCode::RuntimeException,
            ErrorCode::ExecutionProviderFailure,
        ] {
            for message in [CUDA_OOM, DML_REMOVED, DML_RESET] {
                let error = native(code, message).context("OCR encoder initialization");
                assert!(recoverable_gpu_failure(&error), "{error:#}");
                assert_eq!(
                    error.downcast_ref::<ort::Error>().map(ort::Error::code),
                    Some(code)
                );
            }
        }
    }

    #[test]
    fn matching_text_without_native_error_is_not_retryable() {
        assert!(!recoverable_gpu_failure(&anyhow::anyhow!(CUDA_OOM)));
    }

    #[test]
    fn invalid_model_or_input_codes_are_not_retryable_even_with_matching_text() {
        for code in [
            ErrorCode::InvalidArgument,
            ErrorCode::InvalidGraph,
            ErrorCode::InvalidProtobuf,
            ErrorCode::NoSuchFile,
            ErrorCode::NotImplemented,
        ] {
            assert!(!recoverable_gpu_failure(&native(code, CUDA_OOM)));
        }
    }

    #[test]
    fn cancellation_suppresses_gpu_retry_without_erasing_native_error() {
        let error = native(ErrorCode::GenericFailure, CUDA_OOM)
            .context(crate::Cancelled)
            .context("detection");
        assert!(!recoverable_gpu_failure(&error));
        assert!(error.downcast_ref::<ort::Error>().is_some());
    }

    #[test]
    fn host_oom_generic_provider_failures_and_fatal_cuda_errors_are_not_retryable() {
        for message in [
            "BFCArena::AllocateRawInternal Failed to allocate memory for requested buffer",
            "out of memory",
            "CUDAExecutionProvider initialization failed",
            "CUDA failure 2: out of memory ; GPU=0 ; file=cpu_allocator.cc",
            "CUDA failure 2: out of memory ; GPU=0 ; file=core/providers/cuda/cuda_allocator.cc ; expr=cudaMallocHost(&p, size);",
            "CUDA failure 2: out of memory ; GPU=0 ; file=core/providers/cuda/cuda_allocator.cc ; expr=cudaMallocAsync(&p, size, stream);",
            "CUDA failure 700: an illegal memory access was encountered ; GPU=0 ; file=core/providers/cuda/cuda_call.cc",
            "CUDA failure 719: unspecified launch failure ; GPU=0 ; file=core/providers/cuda/cuda_call.cc",
            "DML GPU readback failed with HRESULT 0x8007000E: out of memory",
            "DML GPU readback failed with HRESULT 0x80070057: invalid argument",
            "DML GPU readback failed with HRESULT 0x887A0006: device hung",
            "0x887A0005",
        ] {
            assert!(
                !recoverable_gpu_failure(&native(ErrorCode::GenericFailure, message)),
                "{message}"
            );
        }
    }
}
