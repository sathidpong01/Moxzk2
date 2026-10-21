//! Native OneOCR runtime discovery without a Python runtime.

#[cfg(windows)]
pub mod process;
pub mod runtime;
