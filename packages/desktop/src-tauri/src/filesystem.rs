use serde::Serialize;
use std::path::{Path, PathBuf};
use std::process::Command;
use tauri_plugin_dialog::DialogExt;

/// Directories that are never useful to show in a Terraform project tree and
/// which can be very large (provider mirrors, VCS metadata, etc.).
const IGNORED_DIRS: &[&str] = &[".git", ".terraform", "node_modules", ".idea", ".vscode"];

/// File extensions that make up a Terraform project and are eligible for upload.
const PROJECT_EXTENSIONS: &[&str] = &["tf", "tfvars"];

#[derive(Debug, Serialize)]
pub struct TfFile {
    pub path: String,
    pub name: String,
}

/// A node in the project file tree. Directories carry their `children`; files
/// have an empty `children` list. `is_terraform` flags `.tf` files so the UI can
/// mark them as openable in the read-only viewer (Requirement 5.2, 5.3).
#[derive(Debug, Serialize)]
pub struct FileTreeNode {
    pub path: String,
    pub name: String,
    pub is_dir: bool,
    pub is_terraform: bool,
    pub children: Vec<FileTreeNode>,
}

/// A file gathered for upload to a platform workspace (Requirement 5.6).
#[derive(Debug, Serialize)]
pub struct ProjectFile {
    /// Path relative to the picked project root, using forward slashes.
    pub relative_path: String,
    pub content: String,
}

/// Result of a local `terraform validate` invocation (Requirement 5.4, 5.5).
#[derive(Debug, Serialize)]
pub struct ValidationResult {
    /// Whether a local Terraform CLI was found on PATH.
    pub cli_found: bool,
    /// Detected Terraform version string, when the CLI is present.
    pub version: Option<String>,
    /// Whether `terraform validate` reported the configuration as valid.
    pub success: bool,
    /// Combined stdout/stderr from the validation run.
    pub output: String,
    /// Human-readable install instructions, populated only when the CLI is missing.
    pub install_instructions: Option<String>,
}

fn install_instructions() -> String {
    "Terraform CLI was not found on your system PATH.\n\n\
Install it, then retry:\n\
  • macOS (Homebrew):  brew tap hashicorp/tap && brew install hashicorp/tap/terraform\n\
  • Windows (Chocolatey):  choco install terraform\n\
  • Windows (winget):  winget install --id HashiCorp.Terraform\n\
  • Linux (Debian/Ubuntu):  sudo apt-get install terraform (after adding the HashiCorp apt repo)\n\
  • Manual download:  https://developer.hashicorp.com/terraform/install\n\n\
After installing, ensure `terraform` is available on your PATH and restart the application."
        .to_string()
}

/// Opens the native OS directory picker and returns the selected path, or
/// `None` if the user cancelled (Requirement 5.1).
#[tauri::command]
pub async fn pick_directory(app: tauri::AppHandle) -> Result<Option<String>, String> {
    let path = app.dialog().file().blocking_pick_folder();
    Ok(path.map(|p| p.to_string()))
}

/// Recursively scans `directory` and returns a flat list of every `.tf` file.
/// Retained for backward compatibility; new UI should prefer
/// [`scan_terraform_project`].
#[tauri::command]
pub fn scan_tf_files(directory: String) -> Result<Vec<TfFile>, String> {
    let path = PathBuf::from(&directory);
    if !path.is_dir() {
        return Err("Not a valid directory".to_string());
    }
    let mut files = Vec::new();
    scan_recursive(&path, &mut files).map_err(|e| e.to_string())?;
    Ok(files)
}

fn scan_recursive(dir: &Path, files: &mut Vec<TfFile>) -> std::io::Result<()> {
    for entry in std::fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();
        if path.is_dir() {
            if is_ignored_dir(&path) {
                continue;
            }
            scan_recursive(&path, files)?;
        } else if has_extension(&path, "tf") {
            files.push(TfFile {
                path: path.to_string_lossy().to_string(),
                name: file_name(&path),
            });
        }
    }
    Ok(())
}

/// Scans a directory and returns a pruned file tree that contains only
/// directories leading to `.tf`/`.tfvars` files, plus those files themselves.
/// Directories with no Terraform content are omitted so the tree stays focused
/// on the project structure (Requirement 5.2).
#[tauri::command]
pub fn scan_terraform_project(directory: String) -> Result<Vec<FileTreeNode>, String> {
    let root = PathBuf::from(&directory);
    if !root.is_dir() {
        return Err("Not a valid directory".to_string());
    }
    let tree = build_tree(&root).map_err(|e| e.to_string())?;
    Ok(tree.map(|node| node.children).unwrap_or_default())
}

/// Builds a tree node for `dir`, returning `None` when the directory contains no
/// Terraform files anywhere beneath it.
fn build_tree(dir: &Path) -> std::io::Result<Option<FileTreeNode>> {
    let mut children: Vec<FileTreeNode> = Vec::new();

    let mut entries: Vec<_> = std::fs::read_dir(dir)?.filter_map(|e| e.ok()).collect();
    // Stable ordering: directories first, then files, alphabetically.
    entries.sort_by_key(|e| {
        let p = e.path();
        (!p.is_dir(), file_name(&p).to_lowercase())
    });

    for entry in entries {
        let path = entry.path();
        if path.is_dir() {
            if is_ignored_dir(&path) {
                continue;
            }
            if let Some(child) = build_tree(&path)? {
                children.push(child);
            }
        } else if is_project_file(&path) {
            children.push(FileTreeNode {
                path: path.to_string_lossy().to_string(),
                name: file_name(&path),
                is_dir: false,
                is_terraform: has_extension(&path, "tf"),
                children: Vec::new(),
            });
        }
    }

    if children.is_empty() {
        return Ok(None);
    }

    Ok(Some(FileTreeNode {
        path: dir.to_string_lossy().to_string(),
        name: file_name(dir),
        is_dir: true,
        is_terraform: false,
        children,
    }))
}

/// Reads the contents of a `.tf` file for the read-only viewer (Requirement 5.3).
#[tauri::command]
pub fn read_tf_file(path: String) -> Result<String, String> {
    let canonical = std::fs::canonicalize(&path).map_err(|e| e.to_string())?;
    // Restrict the viewer to Terraform source files.
    if canonical.extension().and_then(|e| e.to_str()) != Some("tf") {
        return Err("Only .tf files can be read".to_string());
    }
    std::fs::read_to_string(&canonical).map_err(|e| e.to_string())
}

/// Collects the contents of every `.tf`/`.tfvars` file under `directory`,
/// returning paths relative to the project root for upload (Requirement 5.6).
#[tauri::command]
pub fn read_project_files(directory: String) -> Result<Vec<ProjectFile>, String> {
    let root = std::fs::canonicalize(&directory).map_err(|e| e.to_string())?;
    if !root.is_dir() {
        return Err("Not a valid directory".to_string());
    }
    let mut files = Vec::new();
    collect_project_files(&root, &root, &mut files).map_err(|e| e.to_string())?;
    if files.is_empty() {
        return Err("No .tf or .tfvars files found in the selected directory".to_string());
    }
    Ok(files)
}

fn collect_project_files(
    root: &Path,
    dir: &Path,
    files: &mut Vec<ProjectFile>,
) -> std::io::Result<()> {
    for entry in std::fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();
        if path.is_dir() {
            if is_ignored_dir(&path) {
                continue;
            }
            collect_project_files(root, &path, files)?;
        } else if is_project_file(&path) {
            let content = std::fs::read_to_string(&path)?;
            let relative = path
                .strip_prefix(root)
                .unwrap_or(&path)
                .to_string_lossy()
                .replace('\\', "/");
            files.push(ProjectFile {
                relative_path: relative,
                content,
            });
        }
    }
    Ok(())
}

/// Runs `terraform validate` against `directory` using the locally installed
/// Terraform CLI. When the CLI is missing, returns a result with install
/// instructions instead of an error (Requirement 5.4, 5.5).
#[tauri::command]
pub fn validate_locally(directory: String) -> Result<ValidationResult, String> {
    let path = PathBuf::from(&directory);
    if !path.is_dir() {
        return Err("Not a valid directory".to_string());
    }

    // Detect the CLI first so we can return friendly install guidance.
    let version = match Command::new("terraform").arg("version").output() {
        Ok(out) if out.status.success() => {
            let text = String::from_utf8_lossy(&out.stdout);
            text.lines().next().map(|l| l.trim().to_string())
        }
        _ => {
            return Ok(ValidationResult {
                cli_found: false,
                version: None,
                success: false,
                output: "Terraform CLI not found.".to_string(),
                install_instructions: Some(install_instructions()),
            });
        }
    };

    let mut combined = String::new();

    // `terraform validate` needs an initialized working directory to resolve
    // modules/providers. Initialize without a backend so no remote state is
    // touched; failures here are surfaced but do not abort validation.
    match Command::new("terraform")
        .args(["init", "-backend=false", "-input=false", "-no-color"])
        .current_dir(&path)
        .output()
    {
        Ok(out) => {
            combined.push_str(&String::from_utf8_lossy(&out.stdout));
            combined.push_str(&String::from_utf8_lossy(&out.stderr));
        }
        Err(e) => {
            combined.push_str(&format!("terraform init failed to start: {e}\n"));
        }
    }

    let validate = Command::new("terraform")
        .args(["validate", "-no-color"])
        .current_dir(&path)
        .output()
        .map_err(|e| format!("Failed to run terraform validate: {e}"))?;

    combined.push_str(&String::from_utf8_lossy(&validate.stdout));
    combined.push_str(&String::from_utf8_lossy(&validate.stderr));

    Ok(ValidationResult {
        cli_found: true,
        version,
        success: validate.status.success(),
        output: combined.trim().to_string(),
        install_instructions: None,
    })
}

fn is_ignored_dir(path: &Path) -> bool {
    match path.file_name().and_then(|n| n.to_str()) {
        Some(name) => name.starts_with('.') || IGNORED_DIRS.contains(&name),
        None => false,
    }
}

fn is_project_file(path: &Path) -> bool {
    path.extension()
        .and_then(|e| e.to_str())
        .map(|ext| PROJECT_EXTENSIONS.contains(&ext))
        .unwrap_or(false)
}

fn has_extension(path: &Path, ext: &str) -> bool {
    path.extension().and_then(|e| e.to_str()) == Some(ext)
}

fn file_name(path: &Path) -> String {
    path.file_name().unwrap_or_default().to_string_lossy().to_string()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    /// Creates a unique temporary directory for a test and returns its path.
    fn temp_dir(tag: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let dir = std::env::temp_dir().join(format!("tfvp-fs-{tag}-{nanos}"));
        fs::create_dir_all(&dir).expect("create temp dir");
        dir
    }

    fn write(path: &Path, contents: &str) {
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).expect("create parent dir");
        }
        fs::write(path, contents).expect("write file");
    }

    #[test]
    fn has_extension_matches_only_exact_extension() {
        assert!(has_extension(Path::new("main.tf"), "tf"));
        assert!(!has_extension(Path::new("main.tfvars"), "tf"));
        assert!(!has_extension(Path::new("README.md"), "tf"));
        assert!(!has_extension(Path::new("noext"), "tf"));
    }

    #[test]
    fn is_project_file_accepts_tf_and_tfvars_only() {
        assert!(is_project_file(Path::new("main.tf")));
        assert!(is_project_file(Path::new("terraform.tfvars")));
        assert!(!is_project_file(Path::new("notes.txt")));
        assert!(!is_project_file(Path::new("script.sh")));
    }

    #[test]
    fn is_ignored_dir_flags_hidden_and_known_dirs() {
        assert!(is_ignored_dir(Path::new("/tmp/.git")));
        assert!(is_ignored_dir(Path::new("/tmp/.terraform")));
        assert!(is_ignored_dir(Path::new("/tmp/node_modules")));
        assert!(is_ignored_dir(Path::new("/tmp/.hidden")));
        assert!(!is_ignored_dir(Path::new("/tmp/modules")));
    }

    #[test]
    fn scan_tf_files_finds_tf_files_recursively() {
        let root = temp_dir("scan-flat");
        write(&root.join("main.tf"), "resource \"null_resource\" \"a\" {}");
        write(&root.join("vars.tfvars"), "x = 1");
        write(&root.join("modules").join("vpc").join("vpc.tf"), "# vpc");
        write(&root.join(".terraform").join("cache.tf"), "# ignored");

        let files = scan_tf_files(root.to_string_lossy().to_string()).expect("scan succeeds");
        let names: Vec<_> = files.iter().map(|f| f.name.clone()).collect();

        // .tf files are included, .tfvars is not (flat scan targets .tf only),
        // and files under ignored directories are skipped.
        assert!(names.contains(&"main.tf".to_string()));
        assert!(names.contains(&"vpc.tf".to_string()));
        assert!(!names.contains(&"vars.tfvars".to_string()));
        assert!(!names.contains(&"cache.tf".to_string()));

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn scan_tf_files_rejects_non_directory() {
        let result = scan_tf_files("/path/that/does/not/exist/xyz".to_string());
        assert!(result.is_err());
    }

    #[test]
    fn scan_terraform_project_prunes_dirs_without_terraform() {
        let root = temp_dir("scan-tree");
        write(&root.join("main.tf"), "# root");
        write(&root.join("modules").join("vpc").join("vpc.tf"), "# vpc");
        // A directory with no terraform content should be pruned entirely.
        write(&root.join("docs").join("guide.md"), "# docs");

        let tree =
            scan_terraform_project(root.to_string_lossy().to_string()).expect("scan succeeds");

        let top_names: Vec<_> = tree.iter().map(|n| n.name.clone()).collect();
        assert!(top_names.contains(&"main.tf".to_string()));
        assert!(top_names.contains(&"modules".to_string()));
        // "docs" has no .tf/.tfvars so it must be pruned.
        assert!(!top_names.contains(&"docs".to_string()));

        // The `main.tf` leaf is flagged as terraform; the modules dir is not.
        let main = tree.iter().find(|n| n.name == "main.tf").unwrap();
        assert!(main.is_terraform && !main.is_dir);
        let modules = tree.iter().find(|n| n.name == "modules").unwrap();
        assert!(modules.is_dir && !modules.is_terraform);

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn scan_terraform_project_orders_dirs_before_files() {
        let root = temp_dir("scan-order");
        write(&root.join("z.tf"), "# z");
        write(&root.join("sub").join("a.tf"), "# a");

        let tree =
            scan_terraform_project(root.to_string_lossy().to_string()).expect("scan succeeds");

        // Directories sort before files, so "sub" precedes "z.tf".
        assert_eq!(tree.len(), 2);
        assert!(tree[0].is_dir);
        assert_eq!(tree[0].name, "sub");
        assert_eq!(tree[1].name, "z.tf");

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn read_tf_file_reads_tf_and_rejects_others() {
        let root = temp_dir("read-file");
        let tf = root.join("main.tf");
        write(&tf, "resource \"aws_s3_bucket\" \"b\" {}");
        let txt = root.join("notes.txt");
        write(&txt, "hello");

        let content = read_tf_file(tf.to_string_lossy().to_string()).expect("read succeeds");
        assert!(content.contains("aws_s3_bucket"));

        let rejected = read_tf_file(txt.to_string_lossy().to_string());
        assert!(rejected.is_err());

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn read_project_files_returns_relative_forward_slash_paths() {
        let root = temp_dir("read-project");
        write(&root.join("main.tf"), "# root");
        write(&root.join("env").join("prod.tfvars"), "region = \"us-east-1\"");
        write(&root.join("docs").join("guide.md"), "ignored");

        let files =
            read_project_files(root.to_string_lossy().to_string()).expect("collect succeeds");
        let paths: Vec<_> = files.iter().map(|f| f.relative_path.clone()).collect();

        assert!(paths.contains(&"main.tf".to_string()));
        assert!(paths.contains(&"env/prod.tfvars".to_string()));
        // Non-project files are excluded.
        assert!(!paths.iter().any(|p| p.ends_with("guide.md")));
        // No backslashes even on Windows.
        assert!(paths.iter().all(|p| !p.contains('\\')));

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn read_project_files_errors_when_no_terraform_files() {
        let root = temp_dir("read-empty");
        write(&root.join("README.md"), "# nothing terraform here");

        let result = read_project_files(root.to_string_lossy().to_string());
        assert!(result.is_err());

        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn validate_locally_rejects_non_directory() {
        let result = validate_locally("/definitely/not/a/dir/xyz".to_string());
        assert!(result.is_err());
    }
}
