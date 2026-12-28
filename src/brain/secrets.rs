//! Masque les mots de passe et les jetons avant qu'une commande soit affichée ou enregistrée
//! (historique). Reconnaît les formes courantes ; un secret passé comme simple mot, sans rien qui
//! l'annonce, ne peut pas être reconnu. Portage de `Secrets.cs`.

use std::sync::LazyLock;

use fancy_regex::{Captures, Regex};

pub const MASK: &str = "••••";

// Une valeur : entre guillemets, ou une suite sans espace. Les références (« $VAR », « %VAR% ») ne sont pas des secrets.
const VALUE: &str = r#"(?<v>"(?![$%])[^"\r\n]+"|'(?![$%])[^'\r\n]+'|(?![$%"'\-•])[^\s"';&|,)}]+)"#;

const NAMES: &str = r"(?:password|passwd|passphrase|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credential)s?";

fn rx(p: &str) -> Regex {
    fancy_regex::RegexBuilder::new(p).backtrack_limit(5_000_000).build().expect("expression de masquage invalide")
}

/// Remplace toutes les occurrences ; None si la recherche a échoué (texte trop long ou trop piégeux).
fn replace_all(r: &Regex, text: &str, f: impl Fn(&Captures) -> String) -> Option<String> {
    let mut out = String::with_capacity(text.len());
    let mut last = 0;
    for c in r.captures_iter(text) {
        let c = c.ok()?;
        let m = c.get(0)?;
        out.push_str(&text[last..m.start()]);
        out.push_str(&f(&c));
        last = m.end();
    }
    out.push_str(&text[last..]);
    Some(out)
}

/// Jetons reconnaissables à leur préfixe (GitHub, OpenAI, Anthropic, Slack, AWS, Google, GitLab, npm, PyPI, JWT).
static TOKEN: LazyLock<Regex> = LazyLock::new(|| {
    rx(r"\b(?:gh[pousr]_[A-Za-z0-9]{8,}|github_pat_[A-Za-z0-9_]{12,}|sk-[A-Za-z0-9_\-]{12,}|xox[abprs]-[A-Za-z0-9\-]{8,}|AKIA[0-9A-Z]{12,}|AIza[0-9A-Za-z_\-]{20,}|glpat-[A-Za-z0-9_\-]{12,}|npm_[A-Za-z0-9]{20,}|pypi-[A-Za-z0-9_\-]{20,}|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}(?:\.[A-Za-z0-9_\-]*)?)")
});

/// Dans l'ordre d'application, comme en C#.
static RULES: LazyLock<Vec<Regex>> = LazyLock::new(|| {
    vec![
        // mot de passe dans une adresse : « https://nom:secret@hote »
        rx(r#"(?i)(?<k>[a-z][a-z0-9+.\-]*://[^/\s:@"']*:)(?<v>[^/\s@"']+)(?=@)"#),
        // « https://jeton@hote »
        rx(r#"(?i)(?<k>[a-z][a-z0-9+.\-]*://)(?<v>[^/\s:@"'•]{16,})(?=@)"#),
        // « Authorization: Bearer x », « X-Api-Key: x »
        rx(r#"(?i)(?<k>\b(?:authorization|x-api-key|api-key|x-auth-token|private-token|cookie)\s*:\s*(?:(?:bearer|basic|token)\s+)?)(?<v>(?!(?:bearer|basic|token)\b)[^\s"'•][^"'\r\n]*)"#),
        rx(r"(?i)(?<k>\bbearer\s+)(?<v>[A-Za-z0-9._~+/\-]{12,}=*)"),
        // « docker login … -p x », « sshpass -p x »
        rx(&format!(r"(?i)(?<k>\b(?:docker|podman)\s+login\b[^;&|\r\n]*?\s-p\s+|\bsshpass\s+-p\s*){VALUE}")),
        // « mysql -pSECRET »
        rx(r#"(?i)(?<k>\b(?:mysql|mysqldump|mariadb)\b[^;&|\r\n]*?\s-p)(?<v>[^\s"'\-•][^\s"']*)"#),
        // « ConvertTo-SecureString "x" -AsPlainText »
        rx(&format!(r"(?i)(?<k>ConvertTo-SecureString\s+(?:-String\s+)?){VALUE}")),
        // « curl -u nom:secret » (seulement curl et wget : ailleurs, « -u » veut dire autre chose)
        rx(r#"(?i)(?<k>\b(?:curl|wget)(?:\.exe)?\b[^;&|\r\n]*?\s(?:-u|--user)[ =]+["']?[^\s:"']+:)(?<v>[^\s"'•]+)"#),
        // « --password x », « --api-key=x », « -Token x »
        rx(&format!(r"(?i)(?<k>(?<![\w])--?[\w\-]*(?:password|passwd|passphrase|secret|token|api-?key|access-?key)(?![\w\-])[ =]+){VALUE}")),
        // « PASSWORD=x », « api_key: x », « $env:GITHUB_TOKEN = 'x' », « Pwd=x; », « ?access_token=x »
        rx(&format!(r#"(?i)(?<k>[\w.\-]*{NAMES}["']?\s*[=:]\s*){VALUE}"#)),
    ]
});

fn quoted(value: &str) -> String {
    let b = value.as_bytes();
    if b.len() >= 2 && (b[0] == b'"' || b[0] == b'\'') && b[b.len() - 1] == b[0] {
        let q = b[0] as char;
        format!("{q}{MASK}{q}")
    } else {
        MASK.to_string()
    }
}

pub fn redact(text: &str) -> String {
    if text.is_empty() {
        return String::new();
    }
    let mut t = text.to_string();
    for r in RULES.iter() {
        let done = replace_all(r, &t, |c: &Captures| {
            let k = c.name("k").map_or("", |m| m.as_str());
            let v = c.name("v").map_or("", |m| m.as_str());
            format!("{k}{}", quoted(v))
        });
        match done {
            Some(x) => t = x,
            // Mieux vaut tout masquer que risquer de montrer un secret qu'on n'a pas su chercher.
            None => return MASK.to_string(),
        }
    }
    replace_all(&TOKEN, &t, |_| MASK.to_string()).unwrap_or_else(|| MASK.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    const S: &str = "Zz9SecretValue123"; // valeur factice

    #[test]
    fn secrets_are_masked() {
        let cases = [
            format!("git clone https://me:{S}@github.com/a/b.git"),
            format!("git clone https://ghp_{S}abcdef@github.com/a/b"),
            format!("curl -H \"Authorization: Bearer {S}\" https://api.example.com"),
            format!("curl -H 'X-Api-Key: {S}' https://api.example.com"),
            format!("curl -u admin:{S} https://example.com"),
            format!("curl \"https://example.com/x?access_token={S}&n=2\""),
            format!("$env:GITHUB_TOKEN = '{S}'; gh release list"),
            format!("set API_KEY={S}"),
            format!("PGPASSWORD={S} psql -h localhost"),
            format!("docker login -u me -p {S}"),
            format!("sshpass -p {S} ssh me@host"),
            format!("mysql -u root -p{S} base"),
            format!("tool --password {S}"),
            format!("tool --api-key={S}"),
            format!("Connect-Thing -Token \"{S}\""),
            format!("ConvertTo-SecureString \"{S}\" -AsPlainText -Force"),
            format!("sqlcmd \"Server=x;User Id=sa;Pwd={S};\""),
            format!("echo sk-ant-{S}"),
        ];
        for c in cases {
            let red = redact(&c);
            assert!(!red.contains(S), "secret encore visible : {red}");
            assert!(red.contains(MASK), "rien de masqué : {red}");
            assert_eq!(red, redact(&red), "pas stable : {red}"); // repasser ne change plus rien
        }
    }

    #[test]
    fn ordinary_commands_are_untouched() {
        for c in [
            "git clone https://github.com/dimitrimabom/BgWatch.git",
            "git clone git@github.com:a/b.git",
            r"python -u C:\Users\me\app.py",
            "git push -u origin main:main",
            "docker run -u 1000:1000 alpine",
            "npm install jsonwebtoken",
            "pip install python-secrets-manager tokenizers==0.19",
            "docker run -p 8080:80 nginx",
            "docker login --password-stdin -u me",
            "flutter build apk --release",
            "gh auth token",
            "$env:GITHUB_TOKEN = $secret",
            "tool --token %MY_TOKEN%",
            "mkdir -p src/tokens",
            "ssh -p 22 me@host",
            "Receiving objects: 45% (1234/2742), 12.30 MiB | 4.10 MiB/s",
            "python train.py --max-tokens 4096",
        ] {
            assert_eq!(redact(c), c);
        }
    }
}
