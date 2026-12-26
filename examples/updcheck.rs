fn main() {
    match bgwatch_rs::updater::latest() {
        Ok(Some(r)) => println!("dernière : {} (plus récente que moi : {}) apk : {}", r.version_text(), bgwatch_rs::updater::is_newer(&r), r.apk_url.is_some()),
        Ok(None) => println!("aucune Release utilisable"),
        Err(e) => println!("erreur : {e}"),
    }
}
