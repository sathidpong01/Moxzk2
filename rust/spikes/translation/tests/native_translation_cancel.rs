#![expect(
    clippy::unwrap_used,
    reason = "Offline socket lifecycle assertions fail loudly"
)]
use moxzk_translation_spike::{providers::*, service::*, transport::TranslationTransport, *};
use serde_json::{Value, json};
use std::{
    io::{Read, Write},
    net::{TcpListener, TcpStream},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread,
    time::{Duration, Instant},
};

fn request(two: bool) -> TranslationRequest {
    let mut blocks = vec![TextBlock {
        block_id: "a".into(),
        source: if two {
            "synthetic ".repeat(240)
        } else {
            "Hello".into()
        },
        translation: String::new(),
        story_generated_translation: None,
    }];
    if two {
        let mut b = blocks[0].clone();
        b.block_id = "b".into();
        blocks.push(b);
    }
    TranslationRequest {
        page_id: "synthetic-cancel".into(),
        revision: 7,
        source_lang: "English".into(),
        target_lang: "English".into(),
        blocks,
    }
}
fn read_request(stream: &mut TcpStream) -> Value {
    stream
        .set_read_timeout(Some(Duration::from_secs(3)))
        .unwrap();
    let mut bytes = Vec::new();
    let mut buffer = [0; 4096];
    loop {
        let size = stream.read(&mut buffer).unwrap();
        assert_ne!(size, 0);
        bytes.extend_from_slice(&buffer[..size]);
        if let Some(index) = bytes.windows(4).position(|v| v == b"\r\n\r\n") {
            let header = String::from_utf8_lossy(&bytes[..index]);
            let size = header
                .lines()
                .find_map(|line| {
                    line.to_lowercase()
                        .strip_prefix("content-length: ")
                        .and_then(|n| n.parse::<usize>().ok())
                })
                .unwrap();
            if bytes.len() >= index + 4 + size {
                return serde_json::from_slice(&bytes[index + 4..index + 4 + size]).unwrap();
            }
        }
    }
}
fn envelope(provider: &str, text: &str) -> String {
    let draft = json!({"translations":[{"block_id":"a","text":text}]}).to_string();
    match provider {
        "ollama" => json!({"done":true,"done_reason":"stop","message":{"content":draft}}),
        "gemini" => {
            json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":draft}]}}]})
        }
        _ => json!({"choices":[{"finish_reason":"stop","message":{"content":draft}}]}),
    }
    .to_string()
}
fn complete(stream: &mut TcpStream, body: &str) {
    write!(
        stream,
        "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
        body.len()
    )
    .unwrap();
}
#[test]
fn cancellation_between_chunks_and_during_retry_never_publishes_or_starts_more_io() {
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .unwrap();
    runtime.block_on(async {
        let transport = TranslationTransport::new(1).unwrap();
        for retry in [false, true] {
            let listener = TcpListener::bind("127.0.0.1:0").unwrap();
            let origin = format!("http://{}", listener.local_addr().unwrap());
            let cancel = Arc::new(AtomicBool::new(false));
            let signal = cancel.clone();
            let server = thread::spawn(move || {
                let (mut stream, _) = listener.accept().unwrap();
                read_request(&mut stream);
                if retry {
                    stream.write_all(b"HTTP/1.1 429 Too Many Requests\r\nContent-Length: 2\r\nRetry-After: 1\r\nConnection: close\r\n\r\n{}").unwrap();
                    thread::sleep(Duration::from_millis(50));
                    signal.store(true, Ordering::Release);
                } else {
                    // Set cancellation before releasing the completed first chunk.
                    signal.store(true, Ordering::Release);
                    complete(&mut stream, &envelope("gemini", "first draft"));
                }
                drop(stream);
                listener.set_nonblocking(true).unwrap();
                thread::sleep(Duration::from_millis(150));
                assert!(listener.accept().is_err(), "Canceled job started another request");
            });
            let config = GeminiConfig {
                model: "Gemini-3.8-Flash".into(),
                api_key: "synthetic".into(),
                timeout_seconds: 5,
                loopback_origin: Some(origin),
            };
            let request = request(!retry);
            let saved = request.clone();
            let mut cache = TranslationCache::new(2, 16384).unwrap();
            let options = TranslationOptions {
                start_local_service: false,
                max_request_bytes: 4400,
                ..Default::default()
            };
            assert_eq!(
                translate_page_async(&request, &config, &options, &mut cache, &transport, &cancel).await.err(),
                Some(TranslationError::Cancelled)
            );
            assert!(cache.is_empty());
            assert_eq!(request, saved);
            server.join().unwrap();
        }
    });
}
#[test]
fn all_provider_sockets_close_before_headers_during_body_and_in_second_chunk() {
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .unwrap();
    runtime.block_on(async {
        let transport=TranslationTransport::new(1).unwrap();
        for name in ["ollama","gemini","custom"] {
            for phase in ["headers","body","chunk2"] {
                let listener=TcpListener::bind("127.0.0.1:0").unwrap();let origin=format!("http://{}",listener.local_addr().unwrap());
                let cancel=Arc::new(AtomicBool::new(false));let signal=cancel.clone();
                let server=thread::spawn(move || {
                    if phase=="chunk2" {let (mut stream,_)=listener.accept().unwrap();read_request(&mut stream);complete(&mut stream,&envelope(name,"first draft"));}
                    let (mut stream,_)=listener.accept().unwrap();read_request(&mut stream);
                    if phase!="headers" {stream.write_all(b"HTTP/1.1 200 OK\r\nContent-Length: 10000\r\nConnection: close\r\n\r\n{\"incomplete\":").unwrap();}
                    thread::sleep(Duration::from_millis(50));let started=Instant::now();signal.store(true,Ordering::Release);
                    let mut byte=[0];let closed=match stream.read(&mut byte) {Ok(0)=>true,Err(e)=>matches!(e.kind(),std::io::ErrorKind::ConnectionReset|std::io::ErrorKind::ConnectionAborted),_=>false};
                    assert!(closed,"Active socket remained open after cancellation: {name}/{phase}");
                    assert!(started.elapsed()<Duration::from_millis(500),"Socket close exceeded 500ms");
                });
                let ollama=OllamaConfig{mode:HostMode::Remote,host:origin.clone(),model:"synthetic".into(),api_key:None,timeout_seconds:5};
                let gemini=GeminiConfig{model:"Gemini-3.8-Flash".into(),api_key:"synthetic".into(),timeout_seconds:5,loopback_origin:Some(origin.clone())};
                let custom=CustomConfig{model:"synthetic".into(),api_key:String::new(),timeout_seconds:5,api_url:origin};
                let provider=match name {"ollama"=>Provider::Ollama(&ollama),"gemini"=>Provider::Gemini(&gemini),_=>Provider::Custom(&custom)};
                let request=request(phase=="chunk2");let saved=request.clone();let mut cache=TranslationCache::new(2,16384).unwrap();
                let options=TranslationOptions{start_local_service:false,max_request_bytes:4400,..Default::default()};
                assert_eq!(translate_page_async(&request,provider,&options,&mut cache,&transport,&cancel).await.err(),Some(TranslationError::Cancelled));
                assert!(cache.is_empty());assert_eq!(request,saved);
                // Drive connection teardown while client/runtime remain alive: joining first
                // would block this single-thread runtime and make the socket evidence false.
                tokio::time::sleep(Duration::from_millis(30)).await;
                server.join().unwrap();
            }
        }
    });
}
#[test]
fn job_deadline_includes_retry_wait_and_admission_is_bounded() {
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .unwrap();
    runtime.block_on(async {
        let listener=TcpListener::bind("127.0.0.1:0").unwrap();let origin=format!("http://{}",listener.local_addr().unwrap());
        let server=thread::spawn(move || {let(mut stream,_)=listener.accept().unwrap();read_request(&mut stream);stream.write_all(b"HTTP/1.1 429 Too Many Requests\r\nContent-Length: 2\r\nRetry-After: 5\r\nConnection: close\r\n\r\n{}").unwrap();listener.set_nonblocking(true).unwrap();thread::sleep(Duration::from_millis(1300));assert!(listener.accept().is_err(),"Retry escaped whole-job deadline");});
        let transport=TranslationTransport::new(1).unwrap();let config=GeminiConfig{model:"Gemini-3.8-Flash".into(),api_key:"synthetic".into(),timeout_seconds:1,loopback_origin:Some(origin)};
        let mut first_cache=TranslationCache::new(1,4096).unwrap();let mut second_cache=TranslationCache::new(1,4096).unwrap();let cancel=AtomicBool::new(false);let request=request(false);let options=TranslationOptions::default();
        let first=translate_page_async(&request,&config,&options,&mut first_cache,&transport,&cancel);
        let second=async {tokio::time::sleep(Duration::from_millis(50)).await;translate_page_async(&request,&config,&options,&mut second_cache,&transport,&cancel).await};
        let (first,second)=tokio::join!(first,second);
        assert_eq!(first.err(),Some(TranslationError::Timeout));assert_eq!(second.err(),Some(TranslationError::Busy));assert!(first_cache.is_empty()&&second_cache.is_empty());
        server.join().unwrap();
        // Admission is released after timeout; pre-canceled jobs do not start IO.
        let cancel=AtomicBool::new(true);
        assert_eq!(translate_page_async(&request,&config,&options,&mut first_cache,&transport,&cancel).await.err(),Some(TranslationError::Cancelled));
        assert!(TranslationTransport::new(0).is_err()&&TranslationTransport::new(5).is_err());
    });
}

#[test]
fn response_limit_rejects_declared_and_streamed_oversized_bodies_without_cache() {
    for declared in [true, false] {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        let server = thread::spawn(move || {
            let (mut stream, _) = listener.accept().unwrap();
            read_request(&mut stream);
            if declared {
                stream
                    .write_all(
                        b"HTTP/1.1 200 OK\r\nContent-Length: 1048577\r\nConnection: close\r\n\r\n",
                    )
                    .unwrap();
            } else {
                stream
                    .write_all(b"HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n")
                    .unwrap();
                // Cancellation of a rejected oversized response may close mid-write.
                let _ = stream.write_all(&vec![b'x'; 1024 * 1024 + 1]);
            }
        });
        let config = CustomConfig {
            model: "synthetic".into(),
            api_key: String::new(),
            timeout_seconds: 5,
            api_url: origin,
        };
        let mut cache = TranslationCache::new(1, 4096).unwrap();
        assert_eq!(
            translate_page(
                &request(false),
                &config,
                &TranslationOptions::default(),
                &mut cache,
                &AtomicBool::new(false)
            )
            .err(),
            Some(TranslationError::InvalidResponse)
        );
        assert!(cache.is_empty());
        server.join().unwrap();
    }
}
#[test]
fn untrusted_local_tls_certificate_is_rejected_without_echoing_endpoint_or_key() {
    // Public synthetic test key/certificate only; deliberately absent from platform trust.
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let origin = format!("https://{}", listener.local_addr().unwrap());
    let server = thread::spawn(move || {
        let cert = rustls::pki_types::CertificateDer::from(
            include_bytes!("fixtures/synthetic-untrusted-cert.der").to_vec(),
        );
        let key =
            rustls::pki_types::PrivateKeyDer::Pkcs8(rustls::pki_types::PrivatePkcs8KeyDer::from(
                include_bytes!("fixtures/synthetic-untrusted-key.der").to_vec(),
            ));
        let config = rustls::ServerConfig::builder()
            .with_no_client_auth()
            .with_single_cert(vec![cert], key)
            .unwrap();
        let (stream, _) = listener.accept().unwrap();
        stream
            .set_read_timeout(Some(Duration::from_secs(2)))
            .unwrap();
        let connection = rustls::ServerConnection::new(Arc::new(config)).unwrap();
        let mut tls = rustls::StreamOwned::new(connection, stream);
        let mut byte = [0];
        assert!(
            tls.read(&mut byte).is_err(),
            "Client trusted an untrusted certificate"
        );
    });
    let config = CustomConfig {
        api_url: origin.clone(),
        model: "synthetic".into(),
        api_key: "synthetic-private-key".into(),
        timeout_seconds: 2,
    };
    let mut cache = TranslationCache::new(1, 4096).unwrap();
    let error = translate_page(
        &request(false),
        &config,
        &TranslationOptions::default(),
        &mut cache,
        &AtomicBool::new(false),
    )
    .err()
    .unwrap();
    assert_eq!(error, TranslationError::Connection);
    assert!(
        !error.to_string().contains(&origin)
            && !error.to_string().contains("synthetic-private-key")
    );
    assert!(cache.is_empty());
    server.join().unwrap();
}
