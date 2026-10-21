use anyhow::{Context, Result};
use moxzk_storage_spike::{Project, V3Reader, v3::convert::import_v3_to_conn};
use rmpv::Value;
use rusqlite::{Connection, types::Value as SqlValue};
use std::path::Path;

fn fixture(path: &Path, variant: bool) -> Result<()> {
    let conn = Connection::open(path)?;
    conn.execute_batch(
        "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
         INSERT INTO meta VALUES('project_format_version','2');
         CREATE TABLE project_manifest(id INTEGER PRIMARY KEY, manifest_blob BLOB NOT NULL);
         CREATE TABLE page_state(page_path TEXT PRIMARY KEY, row_blob BLOB NOT NULL);
         CREATE TABLE blobs(hash TEXT PRIMARY KEY, kind TEXT, ext TEXT, size INTEGER, data BLOB);
         CREATE TABLE future_owner_table(value BLOB);
         INSERT INTO future_owner_table VALUES(X'00FF');",
    )?;
    let manifest = Value::Map(vec![
        ("original_image_files".into(), Value::Array(Vec::new())),
        ("unique_images".into(), Value::Map(Vec::new())),
    ]);
    let mut bytes = Vec::new();
    rmpv::encode::write_value(&mut bytes, &manifest)?;
    conn.execute("INSERT INTO project_manifest VALUES(1,?1)", [bytes])?;
    if variant {
        conn.execute_batch(
            "CREATE TABLE source_fingerprints(path TEXT PRIMARY KEY, size INTEGER NOT NULL,
                mtime_ns INTEGER NOT NULL, hash TEXT NOT NULL, future_note BLOB);
             INSERT INTO source_fingerprints VALUES('ภาษาไทย',3.25,-9223372036854775808,X'0001FF',NULL);
             INSERT INTO source_fingerprints VALUES('empty',0,9223372036854775807,'',X'');
             CREATE TABLE batch_report(id INTEGER PRIMARY KEY CHECK(id=1), report_blob BLOB,
                future_text TEXT, future_real REAL, future_null, future_blob BLOB);
             INSERT INTO batch_report VALUES(1,X'80','line one'||char(0)||'line two',0.125,NULL,X'00FF');",
        )?;
    } else {
        conn.execute_batch(
            "CREATE TABLE source_fingerprints(path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime_ns INTEGER NOT NULL, hash TEXT NOT NULL);
             INSERT INTO source_fingerprints VALUES('owner.png',17,123456789,'asset-hash');
             CREATE TABLE batch_report(id INTEGER PRIMARY KEY CHECK(id=1), report_blob BLOB);
             INSERT INTO batch_report VALUES(1,X'80');",
        )?;
    }
    Ok(())
}

fn table_snapshot(conn: &Connection, name: &str) -> Result<(String, Vec<Vec<SqlValue>>)> {
    let sql = conn.query_row(
        "SELECT sql FROM sqlite_master WHERE type='table' AND name=?1",
        [name],
        |row| row.get(0),
    )?;
    let mut stmt = conn.prepare(&format!("SELECT * FROM \"{name}\" ORDER BY rowid"))?;
    let columns = stmt.column_count();
    let rows = stmt
        .query_map([], |row| {
            (0..columns).map(|column| row.get(column)).collect()
        })?
        .collect::<rusqlite::Result<Vec<Vec<SqlValue>>>>()?;
    Ok((sql, rows))
}

#[test]
fn auxiliary_tables_keep_schema_and_all_sqlite_values_across_v3_generations() -> Result<()> {
    for variant in [false, true] {
        let dir = tempfile::tempdir()?;
        let source = dir.path().join("source.mxpr");
        fixture(&source, variant)?;
        let original_bytes = std::fs::read(&source)?;
        let original = Connection::open(&source)?;
        let tables = ["source_fingerprints", "batch_report", "future_owner_table"];
        let expected = tables
            .iter()
            .map(|name| table_snapshot(&original, name))
            .collect::<Result<Vec<_>>>()?;
        let mut current = source.clone();
        for generation in 1..=2 {
            let destination = dir.path().join(format!("v3_{generation}.mxpr"));
            Project::open(&current)?.save_copy_v3(&destination, &[], false)?;
            let metadata = V3Reader::open(&destination)?
                .read_preserved_metadata()?
                .context("preserved legacy tables")?;
            for name in tables {
                assert!(
                    metadata
                        .preserved_tables
                        .iter()
                        .any(|table| table.name == name)
                );
            }
            let sqlite_copy = dir.path().join(format!("sqlite_{generation}.mxpr"));
            Project::open(&destination)?.save_copy(&sqlite_copy, None)?;
            let conn = Connection::open(&sqlite_copy)?;
            for (name, snapshot) in tables.iter().zip(&expected) {
                assert_eq!(
                    &table_snapshot(&conn, name)?,
                    snapshot,
                    "{name}, variant={variant}, generation={generation}"
                );
            }
            current = destination;
        }
        assert_eq!(std::fs::read(&source)?, original_bytes);
    }
    Ok(())
}

#[test]
fn restore_refuses_nonempty_auxiliary_and_duplicate_unknown_tables() -> Result<()> {
    let dir = tempfile::tempdir()?;
    let source = dir.path().join("source.mxpr");
    fixture(&source, false)?;
    let v3 = dir.path().join("v3.mxpr");
    Project::open(&source)?.save_copy_v3(&v3, &[], false)?;
    for (name, schema, insert) in [
        (
            "source_fingerprints",
            "CREATE TABLE source_fingerprints(path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime_ns INTEGER NOT NULL, hash TEXT NOT NULL)",
            "INSERT INTO source_fingerprints VALUES('sentinel',1,2,'keep')",
        ),
        (
            "batch_report",
            "CREATE TABLE batch_report(id INTEGER PRIMARY KEY CHECK(id=1), report_blob BLOB)",
            "INSERT INTO batch_report VALUES(1,X'80')",
        ),
        (
            "future_owner_table",
            "CREATE TABLE future_owner_table(value BLOB)",
            "INSERT INTO future_owner_table VALUES(X'AA')",
        ),
    ] {
        let conn = Connection::open_in_memory()?;
        conn.execute_batch(schema)?;
        conn.execute_batch(insert)?;
        let before = table_snapshot(&conn, name)?;
        assert!(import_v3_to_conn(&v3, &conn).is_err(), "{name}");
        assert_eq!(table_snapshot(&conn, name)?, before, "{name}");
        for table in ["blobs", "page_state", "project_manifest"] {
            let count: i64 =
                conn.query_row(&format!("SELECT COUNT(*) FROM {table}"), [], |row| {
                    row.get(0)
                })?;
            assert_eq!(count, 0, "Failed import left partial {table}");
        }
    }
    Ok(())
}
