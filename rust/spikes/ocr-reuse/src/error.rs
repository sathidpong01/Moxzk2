#[derive(Debug, thiserror::Error)]
pub enum RapidOcrError {
    #[error("invalid configuration: {0}")]
    Config(String),
    #[error("invalid image: {0}")]
    InvalidImage(String),
    #[error("invalid input: {0}")]
    InvalidInput(String),
}
pub type Result<T> = std::result::Result<T, RapidOcrError>;
