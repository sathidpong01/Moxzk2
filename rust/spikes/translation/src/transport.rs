//! One cancelable, bounded HTTP transport shared by retained providers.
use crate::{TranslationError, check_cancel};
use serde_json::Value;
use std::{future::Future, sync::atomic::AtomicBool, time::Duration};
use tokio::{
    sync::{Semaphore, SemaphorePermit},
    time::Instant,
};

/// Caller-owned reusable async client. Use on the GUI worker's owned Tokio runtime.
/// No credentials, per-request runtime, background job queue or pending admission queue.
pub struct TranslationTransport {
    client: reqwest::Client,
    admission: Semaphore,
}
impl TranslationTransport {
    /// Bound concurrent whole jobs to 1–4; excess jobs immediately return Busy.
    /// HTTP/1 without idle pooling makes cancellation close the active socket.
    pub fn new(max_jobs: usize) -> Result<Self, TranslationError> {
        if !(1..=4).contains(&max_jobs) {
            return Err(TranslationError::InvalidRequest);
        }
        // reqwest's no-provider feature requires explicit crypto initialization.
        // A concurrent initializer may win; either outcome leaves a configured provider.
        if rustls::crypto::CryptoProvider::get_default().is_none() {
            let _ = rustls::crypto::ring::default_provider().install_default();
        }
        let client = reqwest::Client::builder()
            .redirect(reqwest::redirect::Policy::none())
            .retry(reqwest::retry::never())
            .http1_only()
            .pool_max_idle_per_host(0)
            .connect_timeout(Duration::from_secs(10))
            .build()
            .map_err(|_| TranslationError::Provider)?;
        Ok(Self {
            client,
            admission: Semaphore::new(max_jobs),
        })
    }
    pub(crate) fn admit(&self) -> Result<SemaphorePermit<'_>, TranslationError> {
        self.admission
            .try_acquire()
            .map_err(|_| TranslationError::Busy)
    }
    pub(crate) async fn post(
        &self,
        endpoint: &str,
        auth: Option<(&str, String)>,
        body: &Value,
        deadline: Instant,
        cancel: &AtomicBool,
    ) -> Result<(u16, Option<String>, String), TranslationError> {
        let encoded = serde_json::to_vec(body).map_err(|_| TranslationError::InvalidRequest)?;
        self.post_encoded(endpoint, auth, encoded, 65536, deadline, cancel)
            .await
    }
    pub(crate) async fn post_encoded(
        &self,
        endpoint: &str,
        auth: Option<(&str, String)>,
        encoded: Vec<u8>,
        limit: usize,
        deadline: Instant,
        cancel: &AtomicBool,
    ) -> Result<(u16, Option<String>, String), TranslationError> {
        check_cancel(cancel)?;
        if encoded.len() > limit {
            return Err(TranslationError::InvalidRequest);
        }
        let mut request = self
            .client
            .post(endpoint)
            .header("Content-Type", "application/json")
            .header("Connection", "close")
            .body(encoded);
        if let Some((name, value)) = auth {
            let mut value = reqwest::header::HeaderValue::from_str(&value)
                .map_err(|_| TranslationError::InvalidRequest)?;
            value.set_sensitive(true);
            request = request.header(name, value);
        }
        interruptible(
            async {
                let mut response = request.send().await.map_err(map_error)?;
                let status = response.status().as_u16();
                let retry = response
                    .headers()
                    .get("retry-after")
                    .and_then(|h| h.to_str().ok())
                    .map(str::to_owned);
                if response.content_length().is_some_and(|n| n > 1024 * 1024) {
                    return Err(TranslationError::InvalidResponse);
                }
                let mut bytes = Vec::new();
                while let Some(chunk) = response.chunk().await.map_err(map_error)? {
                    if bytes.len() + chunk.len() > 1024 * 1024 {
                        return Err(TranslationError::InvalidResponse);
                    }
                    bytes.extend_from_slice(&chunk);
                }
                let text =
                    String::from_utf8(bytes).map_err(|_| TranslationError::InvalidResponse)?;
                Ok((status, retry, text))
            },
            deadline,
            cancel,
        )
        .await
    }
    pub(crate) async fn model_request(
        &self,
        endpoint: &str,
        auth: Option<String>,
        body: Option<&Value>,
        deadline: Instant,
        cancel: &AtomicBool,
    ) -> Result<reqwest::Response, TranslationError> {
        let mut request = if let Some(body) = body {
            let encoded = serde_json::to_vec(body).map_err(|_| TranslationError::InvalidRequest)?;
            if encoded.len() > 65536 {
                return Err(TranslationError::InvalidRequest);
            }
            self.client
                .post(endpoint)
                .header("Content-Type", "application/json")
                .body(encoded)
        } else {
            self.client.get(endpoint)
        }
        .header("Connection", "close");
        if let Some(auth) = auth {
            let mut value = reqwest::header::HeaderValue::from_str(&auth)
                .map_err(|_| TranslationError::InvalidRequest)?;
            value.set_sensitive(true);
            request = request.header("Authorization", value);
        }
        interruptible(
            async { request.send().await.map_err(map_error) },
            deadline,
            cancel,
        )
        .await
    }
}
pub(crate) fn map_error(error: reqwest::Error) -> TranslationError {
    if error.is_timeout() {
        TranslationError::Timeout
    } else if error.is_connect() {
        TranslationError::Connection
    } else {
        TranslationError::Provider
    }
}
pub(crate) async fn interruptible<T>(
    work: impl Future<Output = Result<T, TranslationError>>,
    deadline: Instant,
    cancel: &AtomicBool,
) -> Result<T, TranslationError> {
    check_cancel(cancel)?;
    tokio::select! {
        biased;
        _=cancelled(cancel)=>Err(TranslationError::Cancelled),
        _=tokio::time::sleep_until(deadline)=>Err(TranslationError::Timeout),
        result=work=> {check_cancel(cancel)?;result}
    }
}
async fn cancelled(cancel: &AtomicBool) {
    loop {
        if check_cancel(cancel).is_err() {
            return;
        }
        tokio::time::sleep(Duration::from_millis(10)).await;
    }
}
pub(crate) fn blocking<T>(
    work: impl Future<Output = Result<T, TranslationError>>,
) -> Result<T, TranslationError> {
    // Compatibility proof boundary: one current-thread runtime for the whole job,
    // not a blocking request in spawn_blocking. GUI workers use the async API.
    if tokio::runtime::Handle::try_current().is_ok() {
        return Err(TranslationError::InvalidRequest);
    }
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .max_blocking_threads(1)
        .build()
        .map_err(|_| TranslationError::Provider)?;
    runtime.block_on(work)
}
