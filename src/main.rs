#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod cad_analyzer;
use cad_analyzer::ActiveModel;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use std::fs;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use tao::dpi::LogicalSize;
use tao::event::{Event, WindowEvent};
use tao::event_loop::{ControlFlow, EventLoopBuilder, EventLoopProxy};
use tao::platform::windows::WindowExtWindows;
use tao::window::WindowBuilder;
use wry::{WebContext, WebViewBuilder};

use windows_sys::Win32::Foundation::{CloseHandle, BOOL, HWND, LPARAM, POINT, RECT};
use windows_sys::Win32::System::Threading::{
    OpenProcess, SetPriorityClass, IDLE_PRIORITY_CLASS, NORMAL_PRIORITY_CLASS,
    PROCESS_SET_INFORMATION,
};
use windows_sys::Win32::UI::HiDpi::GetDpiForWindow;
use windows_sys::Win32::Graphics::Dwm::DwmSetWindowAttribute;
use windows_sys::Win32::Graphics::Gdi::ClientToScreen;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetClientRect, GetWindowLongPtrW, GetWindowRect, GetWindowTextW,
    GetWindowThreadProcessId, IsIconic, IsWindow, IsWindowVisible, IsZoomed, SetWindowLongPtrW,
    SetWindowPos, ShowWindow, GWLP_HWNDPARENT, GWL_EXSTYLE, GWL_STYLE, HWND_TOP,
    SWP_FRAMECHANGED, SWP_NOACTIVATE, SWP_NOZORDER, SW_HIDE, SW_MINIMIZE, SW_RESTORE, SW_SHOWNOACTIVATE,
    WS_CAPTION, WS_EX_APPWINDOW, WS_EX_TOOLWINDOW, WS_MAXIMIZE, WS_MAXIMIZEBOX, WS_MINIMIZEBOX,
    WS_SYSMENU, WS_THICKFRAME,
};

const TOP_BAR_H: i32 = 46;
const SIDEBAR_EXPANDED_W: i32 = 324;
const SIDEBAR_COLLAPSED_W: i32 = 42;
const DWMWA_USE_IMMERSIVE_DARK_MODE: u32 = 20;

#[derive(Debug, Clone)]
enum UserEvent {
    Ipc(String),
    NotesIpc(String),
    VecIpc(String),
    SyncDocked(bool),
    PreloadComplete(String, isize),
}

struct DockSlot {
    child: Option<Child>,
    hwnd: HWND,
    last_rect: (i32, i32, i32, i32),
}

impl Default for DockSlot {
    fn default() -> Self {
        Self {
            child: None,
            hwnd: std::ptr::null_mut(),
            last_rect: (0, 0, 0, 0),
        }
    }
}

#[derive(Serialize, Deserialize, Default)]
struct Settings {
    sc_gpu_backend: Option<String>,
    active_project: Option<String>,
}

#[derive(Serialize, Deserialize, Clone)]
struct LedgerEntry {
    name: String,
    rel_path: String,
    kind: String,
    engine: String,
    size_bytes: u64,
    updated_ts: u64,
}

#[derive(Serialize, Deserialize, Clone)]
struct ProjectLedger {
    project_name: String,
    created_ts: u64,
    updated_ts: u64,
    bom_file: String,
    notes_file: String,
    files: Vec<LedgerEntry>,
}

struct AppState {
    main_hwnd: HWND,
    app_dir: PathBuf,
    projects_root: PathBuf,
    active_project: String,
    local_engines_dir: PathBuf,
    settings_file: PathBuf,
    notes_visible: bool,
    vec_visible: bool,
    client_viewport: Option<(i32, i32, i32, i32)>,
    active_tab: String,
    sidebar_collapsed: bool,
    sc_renderer: String,
    active_model: Option<ActiveModel>,
    docked: HashMap<String, DockSlot>,
}

fn now_ts() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

fn sanitize_project_name(raw: &str) -> String {
    let cleaned: String = raw
        .trim()
        .chars()
        .map(|c| if c.is_alphanumeric() || c == '-' || c == '_' || c == ' ' { c } else { '_' })
        .collect();
    let trimmed = cleaned.trim();
    if trimmed.is_empty() {
        "Default_Project".to_string()
    } else {
        trimmed.to_string()
    }
}

fn classify_file(path: &Path) -> (&'static str, &'static str) {
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or("")
        .to_lowercase();
    match ext.as_str() {
        "step" | "stp" | "sc" | "solidcraft" => ("3D CAD", "SolidCraft"),
        "dxf" | "dwg" | "svg" => ("2D Drawing", "CADCraft"),
        "stl" | "3mf" | "obj" | "gcode" => ("3D Print", "OrcaSlicer"),
        "csv" | "xlsx" | "ods" => ("BOM Sheet", "GridCraft"),
        "png" | "jpg" | "jpeg" | "bmp" | "webp" => ("Image", "Bridge & Converters"),
        _ => ("File", "Explorer"),
    }
}

impl AppState {
    fn new(main_hwnd: HWND) -> Self {
        let app_dir = std::env::current_exe()
            .ok()
            .and_then(|p| p.parent().map(|d| d.to_path_buf()))
            .unwrap_or_else(|| PathBuf::from("."));

        let user_profile = std::env::var("USERPROFILE").unwrap_or_else(|_| ".".into());
        let local_app = std::env::var("LOCALAPPDATA").unwrap_or_else(|_| ".".into());

        let projects_root = PathBuf::from(&user_profile)
            .join("Documents")
            .join("InfiniCAD")
            .join("Projects");
        let local_engines_dir = PathBuf::from(&local_app).join("InfiniCAD").join("engines");
        let settings_file = PathBuf::from(&local_app).join("InfiniCAD").join("settings.json");

        let _ = fs::create_dir_all(&projects_root);
        let _ = fs::create_dir_all(&local_engines_dir);

        let mut sc_renderer = "vulkan".to_string();
        let mut active_project = "Default_Project".to_string();
        if let Ok(txt) = fs::read_to_string(&settings_file) {
            if let Ok(s) = serde_json::from_str::<Settings>(&txt) {
                if let Some(r) = s.sc_gpu_backend {
                    if matches!(r.as_str(), "cpu" | "vulkan" | "dx12") {
                        sc_renderer = r;
                    }
                }
                if let Some(p) = s.active_project {
                    let clean = sanitize_project_name(&p);
                    if !clean.is_empty() {
                        active_project = clean;
                    }
                }
            }
        }

        let mut docked = HashMap::new();
        for eng in ["SolidCraft", "CADCraft", "OrcaSlicer", "GridCraft"] {
            docked.insert(eng.to_string(), DockSlot::default());
        }

        let state = Self {
            main_hwnd,
            app_dir,
            projects_root,
            active_project,
            local_engines_dir,
            settings_file,
            notes_visible: false,
            vec_visible: false,
            client_viewport: None,
            active_tab: "SolidCraft".to_string(),
            sidebar_collapsed: false,
            sc_renderer,
            active_model: None,
            docked,
        };
        state.ensure_project_ready(&state.active_project);
        state
    }

    fn project_dir(&self) -> PathBuf {
        self.projects_root.join(&self.active_project)
    }

    fn ledger_file(&self) -> PathBuf {
        self.project_dir().join("infinicad_project.json")
    }

    fn bom_file(&self) -> PathBuf {
        self.project_dir().join("BOM.csv")
    }

    fn notes_file(&self) -> PathBuf {
        self.project_dir().join("sticky_notes.json")
    }

    fn ensure_project_ready(&self, project_name: &str) {
        let dir = self.projects_root.join(project_name);
        let _ = fs::create_dir_all(dir.join("3d"));
        let _ = fs::create_dir_all(dir.join("2d"));
        let _ = fs::create_dir_all(dir.join("slicer"));
        let bom = dir.join("BOM.csv");
        if !bom.exists() {
            let header = "Part Name,Category,Dimensions (mm),Features / Faces,Qty,Material,Unit Cost ($),Total ($),Supplier / Notes,Last Updated\n";
            let _ = fs::write(&bom, header);
        }
        let notes = dir.join("sticky_notes.json");
        if !notes.exists() {
            let _ = fs::write(&notes, "[]");
        }
        let _ = self.refresh_ledger();
    }

    fn list_projects(&self) -> Vec<String> {
        let mut list = Vec::new();
        if let Ok(entries) = fs::read_dir(&self.projects_root) {
            for e in entries.flatten() {
                if e.path().is_dir() {
                    if let Some(name) = e.file_name().to_str() {
                        list.push(name.to_string());
                    }
                }
            }
        }
        if !list.contains(&self.active_project) {
            list.push(self.active_project.clone());
        }
        list.sort();
        list
    }

    fn refresh_ledger(&self) -> ProjectLedger {
        let dir = self.project_dir();
        let ledger_path = self.ledger_file();
        let created_ts = fs::read_to_string(&ledger_path)
            .ok()
            .and_then(|t| serde_json::from_str::<ProjectLedger>(&t).ok())
            .map(|l| l.created_ts)
            .unwrap_or_else(now_ts);

        let mut files = Vec::new();
        collect_project_files(&dir, &dir, &mut files);
        files.sort_by(|a, b| a.rel_path.to_lowercase().cmp(&b.rel_path.to_lowercase()));

        let ledger = ProjectLedger {
            project_name: self.active_project.clone(),
            created_ts,
            updated_ts: now_ts(),
            bom_file: "BOM.csv".to_string(),
            notes_file: "sticky_notes.json".to_string(),
            files,
        };
        if let Ok(txt) = serde_json::to_string_pretty(&ledger) {
            let _ = fs::write(&ledger_path, txt);
        }
        ledger
    }

    fn import_file_into_project(&self, src: &Path) -> Option<PathBuf> {
        let fname = src.file_name()?.to_str()?;
        let (kind, _) = classify_file(src);
        let sub = match kind {
            "3D CAD" => "3d",
            "2D Drawing" => "2d",
            "3D Print" => "slicer",
            _ => "",
        };
        let dest_dir = if sub.is_empty() { self.project_dir() } else { self.project_dir().join(sub) };
        let _ = fs::create_dir_all(&dest_dir);
        let dest = dest_dir.join(fname);
        if src != dest {
            fs::copy(src, &dest).ok()?;
        }
        let _ = self.refresh_ledger();
        Some(dest)
    }

    fn save_output_to_project(&self, engine: &str, filename: &str, content: &str) -> PathBuf {
        let sub = match engine {
            "SolidCraft" => "3d",
            "CADCraft" => "2d",
            "OrcaSlicer" => "slicer",
            _ => "",
        };
        let dest_dir = if sub.is_empty() { self.project_dir() } else { self.project_dir().join(sub) };
        let _ = fs::create_dir_all(&dest_dir);
        let dest = dest_dir.join(filename);
        let _ = fs::write(&dest, content);
        let _ = self.refresh_ledger();
        dest
    }

    fn save_settings(&self) {
        if let Some(p) = self.settings_file.parent() {
            let _ = fs::create_dir_all(p);
        }
        let s = Settings {
            sc_gpu_backend: Some(self.sc_renderer.clone()),
            active_project: Some(self.active_project.clone()),
        };
        if let Ok(txt) = serde_json::to_string_pretty(&s) {
            let _ = fs::write(&self.settings_file, txt);
        }
    }

    fn upsert_bom_item(&self, name: &str, category: &str, dims: &str, feats: &str) -> usize {
        self.ensure_project_ready(&self.active_project);
        let bom_path = self.bom_file();
        let existing = fs::read_to_string(&bom_path).unwrap_or_default();
        let mut lines: Vec<String> = existing.lines().map(|l| l.to_string()).collect();
        if lines.is_empty() {
            lines.push("Part Name,Category,Dimensions (mm),Features / Faces,Qty,Material,Unit Cost ($),Total ($),Supplier / Notes,Last Updated".into());
        }

        let stamp = format!("t-{}", now_ts());
        let esc = |s: &str| {
            if s.contains(',') || s.contains('"') {
                format!("\"{}\"", s.replace('"', "\"\""))
            } else {
                s.to_string()
            }
        };

        let mut updated = false;
        for idx in 1..lines.len() {
            let cols = parse_csv_line(&lines[idx]);
            if let Some(first) = cols.first() {
                if first.eq_ignore_ascii_case(name) {
                    let qty = cols.get(4).cloned().unwrap_or_else(|| "1".into());
                    let mat = cols.get(5).cloned().unwrap_or_else(|| "PLA / Aluminum".into());
                    let cost = cols.get(6).cloned().unwrap_or_else(|| "0.00".into());
                    let total = cols.get(7).cloned().unwrap_or_else(|| format!("=E{}*G{}", idx + 1, idx + 1));
                    let notes = cols.get(8).cloned().unwrap_or_default();
                    lines[idx] = format!(
                        "{},{},{},{},{},{},{},{},{},{}",
                        esc(name), esc(category), esc(dims), esc(feats),
                        esc(&qty), esc(&mat), esc(&cost), esc(&total), esc(&notes), esc(&stamp)
                    );
                    updated = true;
                    break;
                }
            }
        }

        if !updated {
            let row_num = lines.len() + 1;
            lines.push(format!(
                "{},{},{},{},1,PLA / Aluminum,0.00,=E{}*G{},Auto-synced from InfiniCAD,{}",
                esc(name), esc(category), esc(dims), esc(feats), row_num, row_num, esc(&stamp)
            ));
        }

        let _ = fs::write(&bom_path, lines.join("\n") + "\n");
        let _ = self.refresh_ledger();
        lines.len().saturating_sub(1)
    }

    fn count_bom_rows(&self) -> usize {
        fs::read_to_string(self.bom_file())
            .map(|t| t.lines().count().saturating_sub(1))
            .unwrap_or(0)
    }

    fn find_solidcraft_cli(&self) -> Option<PathBuf> {
        let search_roots = [
            self.app_dir.join("engines").join("solidcraft"),
            self.local_engines_dir.join("solidcraft"),
        ];
        for root in &search_roots {
            if let Some(hit) = find_file_recursive_exact(root, "solidcraft-cli.exe") {
                return Some(hit);
            }
        }
        None
    }

    fn convert_active_to_parametric_sc(&self, tx: f64, ty: f64, tz: f64) -> Result<(PathBuf, String), String> {
        let Some(m) = &self.active_model else {
            return Err("Load a .STEP file first".into());
        };
        let stem = Path::new(&m.name)
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("part");
        let dir3d = self.project_dir().join("3d");
        let _ = fs::create_dir_all(&dir3d);

        // 1. Always write our Rust B-Rep recognized parametric feature script (<stem>_parametric.json)
        let script_json = m.to_solidcraft_parametric_script(tx, ty, tz);
        let script_path = dir3d.join(format!("{}_parametric.json", stem));
        fs::write(&script_path, &script_json).map_err(|e| e.to_string())?;

        let out_sc = dir3d.join(format!("{}_parametric.sc", stem));
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;

        if let Some(cli) = self.find_solidcraft_cli() {
            // Try SolidCraft's built-in parametric reconstructor first (if supported on this STEP)
            if !m.source_path.is_empty() && Path::new(&m.source_path).exists() {
                let recon_json = dir3d.join(format!("{}_reconstructed.json", stem));
                let recon_ok = Command::new(&cli)
                    .args(["reconstruct", &m.source_path, "--out"])
                    .arg(&recon_json)
                    .creation_flags(CREATE_NO_WINDOW)
                    .status()
                    .map(|s| s.success())
                    .unwrap_or(false);
                if recon_ok && recon_json.exists() {
                    let run_ok = Command::new(&cli)
                        .arg("run")
                        .arg(&recon_json)
                        .arg("--save")
                        .arg(&out_sc)
                        .creation_flags(CREATE_NO_WINDOW)
                        .status()
                        .map(|s| s.success())
                        .unwrap_or(false);
                    if run_ok && out_sc.exists() {
                        let _ = self.refresh_ledger();
                        return Ok((out_sc, "Converted STEP → native parametric .sc (full B-Rep feature tree)".into()));
                    }
                }
            }

            // Compile our Rust-recognized parametric feature script (Base Extrude Boss + Holes) into native .sc
            let run_ours = Command::new(&cli)
                .arg("run")
                .arg(&script_path)
                .arg("--allow-errors")
                .arg("--save")
                .arg(&out_sc)
                .creation_flags(CREATE_NO_WINDOW)
                .status()
                .map(|s| s.success())
                .unwrap_or(false);
            if run_ours && out_sc.exists() {
                let _ = self.refresh_ledger();
                return Ok((out_sc, format!("Converted to editable parametric .sc ({} recognized features)", m.recognized_holes.len() + 1)));
            }

            // Fallback: convert STEP into native .sc via solidcraft-cli --in
            if !m.source_path.is_empty() && Path::new(&m.source_path).exists() {
                let imp_ok = Command::new(&cli)
                    .args(["run", "--in", &m.source_path, "--save"])
                    .arg(&out_sc)
                    .creation_flags(CREATE_NO_WINDOW)
                    .status()
                    .map(|s| s.success())
                    .unwrap_or(false);
                if imp_ok && out_sc.exists() {
                    let _ = self.refresh_ledger();
                    return Ok((out_sc, "Converted STEP → native SolidCraft .sc + feature script".into()));
                }
            }
        }

        let _ = self.refresh_ledger();
        Ok((script_path, "Saved parametric feature script (.json) in project 3d/ folder".into()))
    }

    fn find_engine_exe(&self, engine: &str) -> Option<PathBuf> {
        let exe_name = match engine {
            "SolidCraft" => "solidcraft.exe",
            "CADCraft" => "cadcraft.exe",
            "OrcaSlicer" => "orca-slicer.exe",
            "GridCraft" => "gridcraft.exe",
            _ => return None,
        };
        let eng_lower = engine.to_lowercase();
        let search_roots = [
            self.app_dir.join("engines").join(&eng_lower),
            self.local_engines_dir.join(&eng_lower),
        ];
        for root in &search_roots {
            if let Some(hit) = find_file_recursive(root, exe_name) {
                return Some(hit);
            }
        }

        let pf = std::env::var("ProgramFiles").unwrap_or_default();
        let local = std::env::var("LOCALAPPDATA").unwrap_or_default();
        let fallbacks = [
            PathBuf::from(&pf).join(engine).join(exe_name),
            PathBuf::from(&local).join("Programs").join(engine).join(exe_name),
            PathBuf::from(&local).join(engine).join(exe_name),
        ];
        fallbacks.into_iter().find(|p| p.exists())
    }

    fn set_slot_priority(slot: &DockSlot, priority_class: u32) {
        if let Some(child) = &slot.child {
            unsafe {
                let h = OpenProcess(PROCESS_SET_INFORMATION, 0, child.id());
                if !h.is_null() {
                    let _ = SetPriorityClass(h, priority_class);
                    CloseHandle(h);
                }
            }
        }
    }

    fn hide_all_except(&self, active: &str) {
        unsafe {
            for (name, slot) in &self.docked {
                if name != active {
                    if !slot.hwnd.is_null() && IsWindow(slot.hwnd) != 0 {
                        // Minimize first so 3D engines pause GPU/CPU render loops, then hide
                        ShowWindow(slot.hwnd, SW_MINIMIZE);
                        ShowWindow(slot.hwnd, SW_HIDE);
                    }
                    Self::set_slot_priority(slot, IDLE_PRIORITY_CLASS);
                }
            }
        }
    }

    fn compute_viewport_screen_rect(&self) -> Option<(i32, i32, i32, i32)> {
        unsafe {
            if IsIconic(self.main_hwnd) != 0 || IsWindowVisible(self.main_hwnd) == 0 {
                return None;
            }
            let mut rc = RECT { left: 0, top: 0, right: 0, bottom: 0 };
            if GetClientRect(self.main_hwnd, &mut rc) == 0 {
                return None;
            }
            let client_w = rc.right - rc.left;
            let client_h = rc.bottom - rc.top;

            let (rel_x, rel_y, w, h) = if let Some((vx, vy, vw, vh)) = self.client_viewport {
                if vw >= 100 && vh >= 100 && vx + vw <= client_w + 4 && vy + vh <= client_h + 4 {
                    (vx, vy, vw, vh)
                } else {
                    let dpi = GetDpiForWindow(self.main_hwnd).max(96) as f64 / 96.0;
                    let top_h = (TOP_BAR_H as f64 * dpi).round() as i32;
                    let sb_w = ((if self.sidebar_collapsed { SIDEBAR_COLLAPSED_W } else { SIDEBAR_EXPANDED_W }) as f64 * dpi).round() as i32;
                    (0, top_h, client_w - sb_w, client_h - top_h)
                }
            } else {
                let dpi = GetDpiForWindow(self.main_hwnd).max(96) as f64 / 96.0;
                let top_h = (TOP_BAR_H as f64 * dpi).round() as i32;
                let sb_w = ((if self.sidebar_collapsed { SIDEBAR_COLLAPSED_W } else { SIDEBAR_EXPANDED_W }) as f64 * dpi).round() as i32;
                (0, top_h, client_w - sb_w, client_h - top_h)
            };

            if w < 100 || h < 100 {
                return None;
            }
            let mut pt = POINT { x: rel_x, y: rel_y };
            ClientToScreen(self.main_hwnd, &mut pt);
            Some((pt.x, pt.y, w, h))
        }
    }

    fn sync_active_docked(&mut self, force: bool) {
        let cur = self.active_tab.clone();
        let Some((x, y, w, h)) = self.compute_viewport_screen_rect() else {
            self.hide_all_except("");
            return;
        };

        let exe_opt = self.find_engine_exe(&cur);
        let main_hwnd = self.main_hwnd;
        let Some(slot) = self.docked.get_mut(&cur) else {
            return;
        };

        unsafe {
            if (slot.hwnd.is_null() || IsWindow(slot.hwnd) == 0) && slot.child.is_some() {
                if let Some(child) = slot.child.as_mut() {
                    if let Ok(None) = child.try_wait() {
                        if let Some(exe) = exe_opt {
                            let stem = exe.file_stem().and_then(|s| s.to_str()).unwrap_or("");
                            let found = find_main_window(child.id(), stem, main_hwnd);
                            if !found.is_null() {
                                attach_window_inside(found, main_hwnd);
                                slot.hwnd = found;
                                slot.last_rect = (0, 0, 0, 0);
                            }
                        }
                    }
                }
            }

            if slot.hwnd.is_null() || IsWindow(slot.hwnd) == 0 {
                return;
            }
            let mut cur_rc = RECT { left: 0, top: 0, right: 0, bottom: 0 };
            let actual_matches = GetWindowRect(slot.hwnd, &mut cur_rc) != 0
                && (cur_rc.left - x).abs() <= 2
                && (cur_rc.top - y).abs() <= 2
                && ((cur_rc.right - cur_rc.left) - w).abs() <= 2
                && ((cur_rc.bottom - cur_rc.top) - h).abs() <= 2;
            if !force && actual_matches && slot.last_rect == (x, y, w, h) && IsWindowVisible(slot.hwnd) != 0 {
                return;
            }
            Self::set_slot_priority(slot, NORMAL_PRIORITY_CLASS);
            if IsIconic(slot.hwnd) != 0 {
                ShowWindow(slot.hwnd, SW_RESTORE);
            }
            slot.last_rect = (x, y, w, h);
            SetWindowPos(
                slot.hwnd,
                HWND_TOP,
                x,
                y,
                w,
                h,
                SWP_NOACTIVATE | SWP_FRAMECHANGED,
            );
            ShowWindow(slot.hwnd, SW_SHOWNOACTIVATE);
        }
    }

    fn launch_or_dock(&mut self, engine: &str, file_arg: Option<PathBuf>) {
        let Some(exe) = self.find_engine_exe(engine) else {
            return;
        };
        let no_explicit_file = file_arg.is_none();
        let target_arg = if engine == "GridCraft" && no_explicit_file {
            self.ensure_project_ready(&self.active_project);
            Some(self.bom_file())
        } else {
            file_arg
        };

        if target_arg.is_none() || (engine == "GridCraft" && no_explicit_file) {
            let mut already_alive = false;
            if let Some(slot) = self.docked.get_mut(engine) {
                if !slot.hwnd.is_null() && unsafe { IsWindow(slot.hwnd) != 0 } {
                    already_alive = true;
                } else if let Some(child) = slot.child.as_mut() {
                    if let Ok(None) = child.try_wait() {
                        already_alive = true;
                    }
                }
            }
            if already_alive {
                self.active_tab = engine.to_string();
                self.hide_all_except(engine);
                self.sync_active_docked(true);
                return;
            }
        }

        if engine == "GridCraft" {
            if let Some(slot) = self.docked.get_mut("GridCraft") {
                if let Some(mut c) = slot.child.take() {
                    let _ = c.kill();
                }
                slot.hwnd = std::ptr::null_mut();
                slot.last_rect = (0, 0, 0, 0);
            }
        }

        let mut cmd = Command::new(&exe);
        if let Some(parent) = exe.parent() {
            cmd.current_dir(parent);
        }
        if let Some(arg) = &target_arg {
            cmd.arg(arg);
        }
        if engine == "SolidCraft" {
            cmd.env("SOLIDCRAFT_WINDOW_RUNNER", "eframe");
            cmd.env("WGPU_POWER_PREF", "high");
            // Allow VM test env override if explicitly set in parent environment
            let force_cpu = std::env::var("INFINICAD_FORCE_CPU").ok().as_deref() == Some("1");
            let mode = if force_cpu { "cpu" } else { self.sc_renderer.as_str() };
            match mode {
                "cpu" => {
                    cmd.env("SOLIDCRAFT_RENDERER", "cpu");
                    cmd.env("SOLIDCRAFT_GPU_PROBE", "off");
                    cmd.env_remove("WGPU_BACKEND");
                }
                "dx12" => {
                    cmd.env_remove("SOLIDCRAFT_SAFE_MODE");
                    cmd.env_remove("SOLIDCRAFT_RENDERER");
                    cmd.env("WGPU_BACKEND", "dx12");
                }
                _ => {
                    // Full-speed hardware Vulkan GPU default (no Safe Mode!)
                    cmd.env_remove("SOLIDCRAFT_SAFE_MODE");
                    cmd.env_remove("SOLIDCRAFT_RENDERER");
                    cmd.env("WGPU_BACKEND", "vulkan");
                }
            }
        }
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        cmd.creation_flags(CREATE_NO_WINDOW);

        if let Ok(child) = cmd.spawn() {
            let pid = child.id();
            let stem = exe.file_stem().and_then(|s| s.to_str()).unwrap_or("").to_string();
            let main_hwnd = self.main_hwnd;
            let vp = self.compute_viewport_screen_rect();

            let mut found = std::ptr::null_mut();
            let start = Instant::now();
            while start.elapsed() < Duration::from_secs(12) {
                let h = find_main_window(pid, &stem, main_hwnd);
                if !h.is_null() {
                    found = h;
                    unsafe {
                        attach_window_inside(h, main_hwnd);
                        if let Some((x, y, w, hgt)) = vp {
                            SetWindowPos(
                                h,
                                std::ptr::null_mut(),
                                x,
                                y,
                                w,
                                hgt,
                                SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOZORDER,
                            );
                        }
                        ShowWindow(h, SW_SHOWNOACTIVATE);
                    }
                    break;
                }
                std::thread::sleep(Duration::from_millis(15));
            }

            if let Some(slot) = self.docked.get_mut(engine) {
                slot.child = Some(child);
                slot.hwnd = found;
                slot.last_rect = (0, 0, 0, 0);
            }
            self.active_tab = engine.to_string();
            self.hide_all_except(engine);
            self.sync_active_docked(true);
        }
    }

    fn preload_background_engines(&mut self, proxy: EventLoopProxy<UserEvent>) {
        let main_hwnd_raw = self.main_hwnd as isize;
        for eng in ["CADCraft", "OrcaSlicer", "GridCraft"] {
            let Some(exe) = self.find_engine_exe(eng) else { continue; };
            let target_arg = if eng == "GridCraft" {
                self.ensure_project_ready(&self.active_project);
                Some(self.bom_file())
            } else {
                None
            };

            let mut cmd = Command::new(&exe);
            if let Some(parent) = exe.parent() {
                cmd.current_dir(parent);
            }
            if let Some(arg) = &target_arg {
                cmd.arg(arg);
            }
            const CREATE_NO_WINDOW: u32 = 0x0800_0000;
            cmd.creation_flags(CREATE_NO_WINDOW);

            if let Ok(child) = cmd.spawn() {
                let pid = child.id();
                let stem = exe.file_stem().and_then(|s| s.to_str()).unwrap_or("").to_string();
                if let Some(slot) = self.docked.get_mut(eng) {
                    slot.child = Some(child);
                    slot.hwnd = std::ptr::null_mut();
                    slot.last_rect = (0, 0, 0, 0);
                    Self::set_slot_priority(slot, IDLE_PRIORITY_CLASS);
                }
                let eng_name = eng.to_string();
                let p_clone = proxy.clone();
                std::thread::spawn(move || {
                    let main_h = main_hwnd_raw as HWND;
                    let start = Instant::now();
                    while start.elapsed() < Duration::from_secs(20) {
                        let h = find_main_window(pid, &stem, main_h);
                        if !h.is_null() {
                            unsafe {
                                attach_window_inside(h, main_h);
                                ShowWindow(h, SW_MINIMIZE);
                                ShowWindow(h, SW_HIDE);
                            }
                            let _ = p_clone.send_event(UserEvent::PreloadComplete(eng_name, h as isize));
                            return;
                        }
                        std::thread::sleep(Duration::from_millis(20));
                    }
                });
            }
        }
    }

    fn kill_all_engines(&mut self) {
        for slot in self.docked.values_mut() {
            if let Some(mut c) = slot.child.take() {
                let _ = c.kill();
            }
        }
    }

    fn status_json(&self) -> String {
        let ledger = self.refresh_ledger();
        json!({
            "type": "engineStatus",
            "projectDir": self.project_dir().to_string_lossy(),
            "activeProject": self.active_project,
            "projects": self.list_projects(),
            "ledger": ledger,
            "bomRows": self.count_bom_rows(),
            "scRenderer": self.sc_renderer,
            "activeTab": self.active_tab,
            "collapsed": self.sidebar_collapsed,
            "engines": {
                "SolidCraft": self.find_engine_exe("SolidCraft").map(|p| p.to_string_lossy().to_string()),
                "CADCraft": self.find_engine_exe("CADCraft").map(|p| p.to_string_lossy().to_string()),
                "OrcaSlicer": self.find_engine_exe("OrcaSlicer").map(|p| p.to_string_lossy().to_string()),
                "GridCraft": self.find_engine_exe("GridCraft").map(|p| p.to_string_lossy().to_string()),
            }
        })
        .to_string()
    }
}

fn collect_project_files(root: &Path, dir: &Path, out: &mut Vec<LedgerEntry>) {
    let Ok(entries) = fs::read_dir(dir) else { return; };
    for entry in entries.flatten() {
        let p = entry.path();
        if p.is_dir() {
            collect_project_files(root, &p, out);
        } else if let Some(name) = p.file_name().and_then(|n| n.to_str()) {
            if name == "infinicad_project.json" || name == "sticky_notes.json" {
                continue;
            }
            let rel = p.strip_prefix(root).unwrap_or(&p).to_string_lossy().replace('\\', "/");
            let (kind, engine) = classify_file(&p);
            let meta = fs::metadata(&p).ok();
            let size_bytes = meta.as_ref().map(|m| m.len()).unwrap_or(0);
            let updated_ts = meta
                .and_then(|m| m.modified().ok())
                .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
                .map(|d| d.as_secs())
                .unwrap_or(0);
            out.push(LedgerEntry {
                name: name.to_string(),
                rel_path: rel,
                kind: kind.to_string(),
                engine: engine.to_string(),
                size_bytes,
                updated_ts,
            });
        }
    }
}

fn parse_csv_line(line: &str) -> Vec<String> {
    let mut out = Vec::new();
    let mut cur = String::new();
    let mut in_quotes = false;
    let mut chars = line.chars().peekable();
    while let Some(c) = chars.next() {
        if c == '"' {
            if in_quotes && chars.peek() == Some(&'"') {
                cur.push('"');
                chars.next();
            } else {
                in_quotes = !in_quotes;
            }
        } else if c == ',' && !in_quotes {
            out.push(cur.clone());
            cur.clear();
        } else {
            cur.push(c);
        }
    }
    out.push(cur);
    out
}

fn find_file_recursive_exact(dir: &Path, target_lower: &str) -> Option<PathBuf> {
    if !dir.exists() {
        return None;
    }
    let entries = fs::read_dir(dir).ok()?;
    for entry in entries.flatten() {
        let p = entry.path();
        if p.is_dir() {
            if let Some(found) = find_file_recursive_exact(&p, target_lower) {
                return Some(found);
            }
        } else if let Some(name) = p.file_name().and_then(|n| n.to_str()) {
            if name.eq_ignore_ascii_case(target_lower) {
                return Some(p);
            }
        }
    }
    None
}

fn find_file_recursive(dir: &Path, target_lower: &str) -> Option<PathBuf> {
    if !dir.exists() {
        return None;
    }
    let entries = fs::read_dir(dir).ok()?;
    for entry in entries.flatten() {
        let p = entry.path();
        if p.is_dir() {
            if let Some(found) = find_file_recursive(&p, target_lower) {
                return Some(found);
            }
        } else if let Some(name) = p.file_name().and_then(|n| n.to_str()) {
            let nl = name.to_lowercase();
            if nl == target_lower.to_lowercase() && !nl.contains("cli") {
                return Some(p);
            }
        }
    }
    None
}

struct EnumCtx {
    pids: HashSet<u32>,
    title_hint: String,
    main_hwnd: HWND,
    best_hwnd: HWND,
    best_area: i64,
}

unsafe extern "system" fn enum_windows_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
    let ctx = &mut *(lparam as *mut EnumCtx);
    if hwnd == ctx.main_hwnd || IsWindowVisible(hwnd) == 0 {
        return 1;
    }
    let mut pid: u32 = 0;
    GetWindowThreadProcessId(hwnd, &mut pid);
    let mut matched = ctx.pids.contains(&pid);
    if !matched && !ctx.title_hint.is_empty() {
        let mut buf = [0u16; 256];
        let n = GetWindowTextW(hwnd, buf.as_mut_ptr(), 256);
        if n > 0 {
            let title = String::from_utf16_lossy(&buf[..n as usize]).to_lowercase();
            if !title.contains("infinicad") && title.contains(&ctx.title_hint) {
                matched = true;
            }
        }
    }
    if !matched {
        return 1;
    }
    let mut rc = RECT { left: 0, top: 0, right: 0, bottom: 0 };
    if GetWindowRect(hwnd, &mut rc) == 0 {
        return 1;
    }
    let w = (rc.right - rc.left) as i64;
    let h = (rc.bottom - rc.top) as i64;
    if w >= 300 && h >= 200 && w * h > ctx.best_area {
        ctx.best_area = w * h;
        ctx.best_hwnd = hwnd;
    }
    1
}

fn find_main_window(root_pid: u32, exe_stem: &str, main_hwnd: HWND) -> HWND {
    let mut pids = HashSet::new();
    pids.insert(root_pid);
    let hint = match exe_stem.to_lowercase().as_str() {
        s if s.contains("solidcraft") => "solidcraft",
        s if s.contains("cadcraft") => "cadcraft",
        s if s.contains("orca") => "orca",
        s if s.contains("gridcraft") => "gridcraft",
        _ => "",
    }
    .to_string();
    let mut ctx = EnumCtx {
        pids,
        title_hint: hint,
        main_hwnd,
        best_hwnd: std::ptr::null_mut(),
        best_area: 0,
    };
    unsafe {
        EnumWindows(Some(enum_windows_cb), &mut ctx as *mut EnumCtx as LPARAM);
    }
    ctx.best_hwnd
}

unsafe fn attach_window_inside(hwnd: HWND, owner_hwnd: HWND) {
    if IsZoomed(hwnd) != 0 {
        ShowWindow(hwnd, SW_RESTORE);
    }
    let mut style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    style &= !((WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_MAXIMIZE) as isize);
    SetWindowLongPtrW(hwnd, GWL_STYLE, style);

    let mut ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    ex = (ex & !(WS_EX_APPWINDOW as isize)) | (WS_EX_TOOLWINDOW as isize);
    SetWindowLongPtrW(hwnd, GWL_EXSTYLE, ex);

    SetWindowLongPtrW(hwnd, GWLP_HWNDPARENT, owner_hwnd as isize);
}

fn resolve_asset(app_dir: &Path, name: &str) -> PathBuf {
    let p = app_dir.join("assets").join(name);
    if p.exists() {
        p
    } else {
        app_dir.join(name)
    }
}

fn send_js(webview: &wry::WebView, json_str: &str) {
    let escaped = serde_json::to_string(json_str).unwrap_or_else(|_| "\"{}\"".into());
    let script = format!("window.__onNativeMessage && window.__onNativeMessage(JSON.parse({}));", escaped);
    let _ = webview.evaluate_script(&script);
}

fn send_notes_js(webview: &wry::WebView, json_str: &str) {
    let escaped = serde_json::to_string(json_str).unwrap_or_else(|_| "\"{}\"".into());
    let script = format!("window.__onNotesMessage && window.__onNotesMessage(JSON.parse({}));", escaped);
    let _ = webview.evaluate_script(&script);
}

fn push_project_notes(st: &AppState, notes_webview: &wry::WebView) {
    let notes_val: Value = fs::read_to_string(st.notes_file())
        .ok()
        .and_then(|t| serde_json::from_str(&t).ok())
        .unwrap_or_else(|| json!([]));
    let payload = json!({"type": "notesLoaded", "notes": notes_val}).to_string();
    send_notes_js(notes_webview, &payload);
}

fn serve_asset(app_dir: &Path, uri_path: &str) -> wry::http::Response<std::borrow::Cow<'static, [u8]>> {
    let clean = uri_path.trim_start_matches('/').split('?').next().unwrap_or("shell.html");
    let fname = if clean.is_empty() { "shell.html" } else { clean };
    let path = resolve_asset(app_dir, fname);
    let mime = match path.extension().and_then(|e| e.to_str()).unwrap_or("").to_lowercase().as_str() {
        "html" => "text/html; charset=utf-8",
        "png" => "image/png",
        "ico" => "image/x-icon",
        "svg" => "image/svg+xml",
        "js" => "application/javascript",
        "css" => "text/css",
        _ => "application/octet-stream",
    };
    let bytes = fs::read(&path).unwrap_or_else(|_| b"Asset not found".to_vec());
    wry::http::Response::builder()
        .header("Content-Type", mime)
        .body(std::borrow::Cow::Owned(bytes))
        .unwrap()
}

fn main() {
    std::panic::set_hook(Box::new(|info| {
        if let Ok(local) = std::env::var("LOCALAPPDATA") {
            let dir = PathBuf::from(local).join("InfiniCAD");
            let _ = fs::create_dir_all(&dir);
            if let Ok(mut f) = fs::OpenOptions::new().create(true).append(true).open(dir.join("crash.log")) {
                use std::io::Write;
                let _ = writeln!(f, "{info}");
            }
        }
    }));
    let event_loop = EventLoopBuilder::<UserEvent>::with_user_event().build();
    let proxy: EventLoopProxy<UserEvent> = event_loop.create_proxy();

    let window = WindowBuilder::new()
        .with_title("InfiniCAD v0.2-beta (Rust) — SolidCraft · CADCraft · OrcaSlicer · GridCraft")
        .with_inner_size(LogicalSize::new(1000.0, 700.0))
        .build(&event_loop)
        .expect("Failed to create InfiniCAD window");

    let main_hwnd = window.hwnd() as HWND;
    unsafe {
        let dark: i32 = 1;
        let _ = DwmSetWindowAttribute(
            main_hwnd,
            DWMWA_USE_IMMERSIVE_DARK_MODE,
            &dark as *const i32 as *const _,
            std::mem::size_of::<i32>() as u32,
        );
    }

    let state = Arc::new(Mutex::new(AppState::new(main_hwnd)));
    let app_dir = state.lock().unwrap().app_dir.clone();
    let local_app = std::env::var("LOCALAPPDATA").unwrap_or_else(|_| ".".into());
    let wv_data = PathBuf::from(&local_app).join("InfiniCAD").join("WebView2");
    let _ = fs::create_dir_all(&wv_data);

    let mut web_context = WebContext::new(Some(wv_data));
    let proto_dir1 = app_dir.clone();
    let ipc_proxy = proxy.clone();
    let webview = WebViewBuilder::with_web_context(&mut web_context)
        .with_custom_protocol("infinicad".into(), move |_id, request| {
            serve_asset(&proto_dir1, request.uri().path())
        })
        .with_url("http://infinicad.localhost/shell.html")
        .with_ipc_handler(move |req| {
            let _ = ipc_proxy.send_event(UserEvent::Ipc(req.body().to_string()));
        })
        .build(&window)
        .expect("Failed to initialize WebView2 shell");

    let notes_window = WindowBuilder::new()
        .with_title("InfiniCAD Sticky Notes")
        .with_inner_size(LogicalSize::new(340.0, 440.0))
        .with_decorations(false)
        .with_always_on_top(true)
        .with_visible(false)
        .build(&event_loop)
        .expect("Failed to create Sticky Notes window");

    let notes_hwnd = notes_window.hwnd() as HWND;
    unsafe {
        let mut ex = GetWindowLongPtrW(notes_hwnd, GWL_EXSTYLE);
        ex = (ex & !(WS_EX_APPWINDOW as isize)) | (WS_EX_TOOLWINDOW as isize);
        SetWindowLongPtrW(notes_hwnd, GWL_EXSTYLE, ex);
        SetWindowLongPtrW(notes_hwnd, GWLP_HWNDPARENT, main_hwnd as isize);
    }

    let wv_notes_data = PathBuf::from(&local_app).join("InfiniCAD").join("WebView2_Notes");
    let _ = fs::create_dir_all(&wv_notes_data);
    let mut notes_ctx = WebContext::new(Some(wv_notes_data));
    let proto_dir2 = app_dir.clone();
    let notes_proxy = proxy.clone();
    let notes_webview = WebViewBuilder::with_web_context(&mut notes_ctx)
        .with_custom_protocol("infinicad".into(), move |_id, request| {
            serve_asset(&proto_dir2, request.uri().path())
        })
        .with_url("http://infinicad.localhost/notes.html")
        .with_ipc_handler(move |req| {
            let _ = notes_proxy.send_event(UserEvent::NotesIpc(req.body().to_string()));
        })
        .build(&notes_window)
        .expect("Failed to initialize Sticky Notes WebView");

    let vec_window = WindowBuilder::new()
        .with_title("InfiniCAD Image Vectorizer")
        .with_inner_size(LogicalSize::new(720.0, 520.0))
        .with_decorations(false)
        .with_always_on_top(true)
        .with_visible(false)
        .build(&event_loop)
        .expect("Failed to create Vectorizer window");

    let vec_hwnd = vec_window.hwnd() as HWND;
    unsafe {
        let mut ex = GetWindowLongPtrW(vec_hwnd, GWL_EXSTYLE);
        ex = (ex & !(WS_EX_APPWINDOW as isize)) | (WS_EX_TOOLWINDOW as isize);
        SetWindowLongPtrW(vec_hwnd, GWL_EXSTYLE, ex);
        SetWindowLongPtrW(vec_hwnd, GWLP_HWNDPARENT, main_hwnd as isize);
    }

    let wv_vec_data = PathBuf::from(&local_app).join("InfiniCAD").join("WebView2_Vec");
    let _ = fs::create_dir_all(&wv_vec_data);
    let mut vec_ctx = WebContext::new(Some(wv_vec_data));
    let proto_dir3 = app_dir.clone();
    let vec_proxy = proxy.clone();
    let _vec_webview = WebViewBuilder::with_web_context(&mut vec_ctx)
        .with_custom_protocol("infinicad".into(), move |_id, request| {
            serve_asset(&proto_dir3, request.uri().path())
        })
        .with_url("http://infinicad.localhost/vectorizer.html")
        .with_ipc_handler(move |req| {
            let _ = vec_proxy.send_event(UserEvent::VecIpc(req.body().to_string()));
        })
        .build(&vec_window)
        .expect("Failed to initialize Vectorizer WebView");

    let tick_proxy = proxy.clone();
    std::thread::spawn(move || loop {
        std::thread::sleep(Duration::from_millis(50));
        if tick_proxy.send_event(UserEvent::SyncDocked(false)).is_err() {
            break;
        }
    });

    let mut initial_launched = false;

    event_loop.run(move |event, _, control_flow| {
        *control_flow = ControlFlow::Wait;
        let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        match event {
            Event::WindowEvent { window_id, event: WindowEvent::CloseRequested, .. } => {
                if window_id == notes_window.id() {
                    if let Ok(mut st) = state.lock() { st.notes_visible = false; }
                    notes_window.set_visible(false);
                    return;
                }
                if window_id == vec_window.id() {
                    if let Ok(mut st) = state.lock() { st.vec_visible = false; }
                    vec_window.set_visible(false);
                    return;
                }
                if let Ok(mut st) = state.lock() {
                    st.kill_all_engines();
                }
                *control_flow = ControlFlow::Exit;
            }
            Event::WindowEvent { event: WindowEvent::Resized(_) | WindowEvent::Moved(_) | WindowEvent::Focused(true), .. } => {
                if let Ok(mut st) = state.try_lock() {
                    st.sync_active_docked(true);
                }
            }
            Event::UserEvent(UserEvent::PreloadComplete(eng, hwnd_raw)) => {
                if let Ok(mut st) = state.lock() {
                    let h = hwnd_raw as HWND;
                    if let Some(slot) = st.docked.get_mut(&eng) {
                        slot.hwnd = h;
                        slot.last_rect = (0, 0, 0, 0);
                    }
                    if st.active_tab == eng {
                        st.sync_active_docked(true);
                    } else {
                        st.hide_all_except(&st.active_tab.clone());
                    }
                    let s = st.status_json();
                    send_js(&webview, &s);
                }
            }
            Event::UserEvent(UserEvent::SyncDocked(force)) => {
                if let Ok(mut st) = state.lock() {
                    if !initial_launched {
                        initial_launched = true;
                        let status = st.status_json();
                        send_js(&webview, &status);
                        st.preload_background_engines(proxy.clone());
                        if st.find_engine_exe("SolidCraft").is_some() {
                            st.launch_or_dock("SolidCraft", None);
                        }
                    } else {
                        st.sync_active_docked(force);
                    }
                }
            }
            Event::UserEvent(UserEvent::Ipc(raw)) => {
                let Ok(v) = serde_json::from_str::<Value>(&raw) else { return; };
                let msg_type = v.get("type").and_then(|t| t.as_str()).unwrap_or("");

                match msg_type {
                    "getStatus" | "shellReady" => {
                        if let Ok(st) = state.lock() {
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    "switchProject" | "createProject" => {
                        let raw_name = v.get("name").and_then(|x| x.as_str()).unwrap_or("Default_Project");
                        let clean = sanitize_project_name(raw_name);
                        if let Ok(mut st) = state.lock() {
                            st.active_project = clean.clone();
                            st.ensure_project_ready(&clean);
                            st.save_settings();
                            push_project_notes(&st, &notes_webview);
                            let s = st.status_json();
                            send_js(&webview, &s);
                            let toast = json!({"type": "toast", "msg": format!("Active project: {} (ledger, BOM & notes synced)", clean)}).to_string();
                            send_js(&webview, &toast);
                        }
                    }
                    "importToProject" => {
                        if let Ok(st) = state.lock() { st.hide_all_except(""); }
                        if let Some(paths) = rfd::FileDialog::new()
                            .set_title("Import CAD, Drawing, Slicer, or Reference Files into Project")
                            .pick_files()
                        {
                            if let Ok(st) = state.lock() {
                                let mut count = 0;
                                for p in paths {
                                    if st.import_file_into_project(&p).is_some() {
                                        count += 1;
                                    }
                                }
                                let s = st.status_json();
                                send_js(&webview, &s);
                                let toast = json!({"type": "toast", "msg": format!("Imported {} file(s) into project ledger", count)}).to_string();
                                send_js(&webview, &toast);
                            }
                        }
                        if let Ok(mut st) = state.lock() { st.sync_active_docked(true); }
                    }
                    "openLedgerFile" => {
                        let rel = v.get("relPath").and_then(|x| x.as_str()).unwrap_or("");
                        if let Ok(mut st) = state.lock() {
                            let full = st.project_dir().join(rel);
                            if full.exists() {
                                let ext = full.extension().and_then(|e| e.to_str()).unwrap_or("").to_lowercase();
                                if matches!(ext.as_str(), "step" | "stp" | "stl") {
                                    if let Ok(m) = cad_analyzer::analyze_file(&full) {
                                        let sum = m.summary();
                                        st.active_model = Some(m);
                                        send_js(&webview, &json!({"type": "modelAnalyzed", "model": sum}).to_string());
                                    }
                                }
                                let (_, engine) = classify_file(&full);
                                if matches!(engine, "SolidCraft" | "CADCraft" | "OrcaSlicer" | "GridCraft") {
                                    st.launch_or_dock(engine, Some(full));
                                } else {
                                    let _ = Command::new("explorer.exe").arg(&full).spawn();
                                }
                                let s = st.status_json();
                                send_js(&webview, &s);
                            }
                        }
                    }
                    "switchTab" => {
                        let tab = v.get("tab").and_then(|t| t.as_str()).unwrap_or("SolidCraft").to_string();
                        if let Ok(mut st) = state.lock() {
                            st.active_tab = tab.clone();
                            st.hide_all_except(&tab);
                            if matches!(tab.as_str(), "SolidCraft" | "CADCraft" | "OrcaSlicer" | "GridCraft") {
                                if st.find_engine_exe(&tab).is_some() {
                                    st.launch_or_dock(&tab, None);
                                }
                            }
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    "toggleSidebar" => {
                        let collapsed = v.get("collapsed").and_then(|c| c.as_bool()).unwrap_or(false);
                        if let Ok(mut st) = state.lock() {
                            st.sidebar_collapsed = collapsed;
                            st.sync_active_docked(true);
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    "setScRenderer" => {
                        let mode = v.get("mode").and_then(|m| m.as_str()).unwrap_or("cpu");
                        if matches!(mode, "cpu" | "vulkan" | "dx12") {
                            if let Ok(mut st) = state.lock() {
                                st.sc_renderer = mode.to_string();
                                st.save_settings();
                                if let Some(slot) = st.docked.get_mut("SolidCraft") {
                                    if let Some(mut c) = slot.child.take() {
                                        let _ = c.kill();
                                    }
                                    slot.hwnd = std::ptr::null_mut();
                                    slot.last_rect = (0, 0, 0, 0);
                                }
                                st.launch_or_dock("SolidCraft", None);
                                let s = st.status_json();
                                send_js(&webview, &s);
                            }
                        }
                    }
                    "syncBom" => {
                        let name = v.get("name").and_then(|x| x.as_str()).unwrap_or("Part");
                        let category = v.get("category").and_then(|x| x.as_str()).unwrap_or("3D Part");
                        let dims = v.get("dims").and_then(|x| x.as_str()).unwrap_or("-");
                        let feats = v.get("feats").and_then(|x| x.as_str()).unwrap_or("-");
                        let open_grid = v.get("openGrid").and_then(|x| x.as_bool()).unwrap_or(false);
                        if let Ok(mut st) = state.lock() {
                            let rows = st.upsert_bom_item(name, category, dims, feats);
                            if open_grid && st.find_engine_exe("GridCraft").is_some() {
                                let bom_path = st.bom_file();
                                st.launch_or_dock("GridCraft", Some(bom_path));
                            }
                            let s = st.status_json();
                            send_js(&webview, &s);
                            let toast = json!({"type": "toast", "msg": format!("Project BOM updated ({} parts) — manual edits preserved", rows)}).to_string();
                            send_js(&webview, &toast);
                        }
                    }
                    "reloadBomInGridCraft" => {
                        if let Ok(mut st) = state.lock() {
                            let bom_path = st.bom_file();
                            st.launch_or_dock("GridCraft", Some(bom_path));
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    "viewportRect" => {
                        let x = v.get("x").and_then(|n| n.as_i64()).unwrap_or(0) as i32;
                        let y = v.get("y").and_then(|n| n.as_i64()).unwrap_or(0) as i32;
                        let w = v.get("w").and_then(|n| n.as_i64()).unwrap_or(0) as i32;
                        let h = v.get("h").and_then(|n| n.as_i64()).unwrap_or(0) as i32;
                        if w >= 100 && h >= 100 {
                            if let Ok(mut st) = state.lock() {
                                st.client_viewport = Some((x, y, w, h));
                                st.sync_active_docked(true);
                            }
                        }
                    }
                    "toggleVec" => {
                        if let Ok(mut st) = state.lock() {
                            st.vec_visible = !st.vec_visible;
                            vec_window.set_visible(st.vec_visible);
                            if st.vec_visible {
                                vec_window.set_focus();
                            }
                        }
                    }
                    "toggleNotes" => {
                        if let Ok(mut st) = state.lock() {
                            st.notes_visible = !st.notes_visible;
                            notes_window.set_visible(st.notes_visible);
                            if st.notes_visible {
                                push_project_notes(&st, &notes_webview);
                                notes_window.set_focus();
                            }
                        }
                    }
                    "openWorkspace" => {
                        if let Ok(st) = state.lock() {
                            let _ = Command::new("explorer.exe").arg(st.project_dir()).spawn();
                        }
                    }
                    "openModelDialog" => {
                        if let Ok(st) = state.lock() { st.hide_all_except(""); }
                        if let Some(path) = rfd::FileDialog::new()
                            .set_title("Load .STEP or .STL into InfiniCAD STEP Analyzer")
                            .add_filter("3D CAD Models", &["step", "stp", "stl", "STEP", "STP", "STL"])
                            .pick_file()
                        {
                            if let Ok(mut st) = state.lock() {
                                let dest = st.import_file_into_project(&path).unwrap_or(path);
                                match cad_analyzer::analyze_file(&dest) {
                                    Ok(m) => {
                                        let sum = m.summary();
                                        let dims = format!("{:.2} x {:.2} x {:.2}", m.w, m.h, m.d);
                                        let _ = st.upsert_bom_item(&m.name, &m.category, &dims, &m.bom_feats_str());
                                        st.active_model = Some(m);
                                        let msg = json!({"type": "modelAnalyzed", "model": sum}).to_string();
                                        send_js(&webview, &msg);
                                        let s = st.status_json();
                                        send_js(&webview, &s);
                                        let toast = json!({"type": "toast", "msg": format!("Analyzed {} & synced to BOM", sum.name)}).to_string();
                                        send_js(&webview, &toast);
                                    }
                                    Err(err) => {
                                        let toast = json!({"type": "toast", "msg": format!("Analyzer error: {}", err)}).to_string();
                                        send_js(&webview, &toast);
                                    }
                                }
                            }
                        }
                        if let Ok(mut st) = state.lock() { st.sync_active_docked(true); }
                    }
                    "convertToParametricSc" => {
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        if let Ok(mut st) = state.lock() {
                            match st.convert_active_to_parametric_sc(tx, ty, tz) {
                                Ok((out_path, msg)) => {
                                    if out_path.extension().and_then(|e| e.to_str()) == Some("sc") {
                                        st.launch_or_dock("SolidCraft", Some(out_path));
                                    }
                                    let s = st.status_json();
                                    send_js(&webview, &s);
                                    send_js(&webview, &json!({"type": "toast", "msg": msg}).to_string());
                                }
                                Err(err) => {
                                    send_js(&webview, &json!({"type": "toast", "msg": err}).to_string());
                                }
                            }
                        }
                    }
                    "projectToCADCraft" => {
                        let view = v.get("view").and_then(|x| x.as_str()).unwrap_or("top");
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        if let Ok(mut st) = state.lock() {
                            if let Some(m) = st.active_model.clone() {
                                let dxf = m.to_dxf(view, tx, ty, tz);
                                let stem = Path::new(&m.name).file_stem().and_then(|s| s.to_str()).unwrap_or("part");
                                let p = st.save_output_to_project("CADCraft", &format!("{}_{}.dxf", stem, view), &dxf);
                                st.launch_or_dock("CADCraft", Some(p));
                                let s = st.status_json();
                                send_js(&webview, &s);
                            } else {
                                send_js(&webview, &json!({"type": "toast", "msg": "Load a .STEP or .STL part first"}).to_string());
                            }
                        }
                    }
                    "saveProjSvg" => {
                        let view = v.get("view").and_then(|x| x.as_str()).unwrap_or("top");
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        if let Ok(st) = state.lock() {
                            if let Some(m) = st.active_model.clone() {
                                let svg = m.to_svg(view, tx, ty, tz);
                                let stem = Path::new(&m.name).file_stem().and_then(|s| s.to_str()).unwrap_or("part");
                                let fname = format!("{}_{}.svg", stem, view);
                                let _ = st.save_output_to_project("CADCraft", &fname, &svg);
                                let s = st.status_json();
                                send_js(&webview, &s);
                                send_js(&webview, &json!({"type": "toast", "msg": format!("Saved 1:1 {} into project 2d/ folder", fname)}).to_string());
                            } else {
                                send_js(&webview, &json!({"type": "toast", "msg": "Load a .STEP or .STL part first"}).to_string());
                            }
                        }
                    }
                    "sendToOrca" => {
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        if let Ok(mut st) = state.lock() {
                            if let Some(m) = st.active_model.clone() {
                                let stl = m.to_scaled_stl(tx, ty, tz);
                                let stem = Path::new(&m.name).file_stem().and_then(|s| s.to_str()).unwrap_or("part");
                                let p = st.save_output_to_project("OrcaSlicer", &format!("{}_scaled.stl", stem), &stl);
                                st.launch_or_dock("OrcaSlicer", Some(p));
                                let s = st.status_json();
                                send_js(&webview, &s);
                            } else {
                                send_js(&webview, &json!({"type": "toast", "msg": "Load a .STEP or .STL part first"}).to_string());
                            }
                        }
                    }
                    "saveScaledStl" => {
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let model_opt = state.lock().ok().and_then(|st| st.active_model.clone());
                        if let Some(m) = model_opt {
                            let stl = m.to_scaled_stl(tx, ty, tz);
                            if let Ok(st) = state.lock() { st.hide_all_except(""); }
                            let stem = Path::new(&m.name).file_stem().and_then(|s| s.to_str()).unwrap_or("part");
                            if let Some(path) = rfd::FileDialog::new().set_file_name(format!("{}_scaled.stl", stem)).save_file() {
                                let _ = fs::write(&path, &stl);
                            }
                            if let Ok(mut st) = state.lock() { st.sync_active_docked(true); }
                        } else {
                            send_js(&webview, &json!({"type": "toast", "msg": "Load a .STEP or .STL part first"}).to_string());
                        }
                    }
                    "syncActiveToBom" => {
                        let tx = v.get("x").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let ty = v.get("y").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let tz = v.get("z").and_then(|x| x.as_f64()).unwrap_or(0.0);
                        let open_grid = v.get("openGrid").and_then(|x| x.as_bool()).unwrap_or(true);
                        if let Ok(mut st) = state.lock() {
                            if let Some(m) = st.active_model.clone() {
                                let dx = if tx > 0.0 { tx } else { m.w };
                                let dy = if ty > 0.0 { ty } else { m.h };
                                let dz = if tz > 0.0 { tz } else { m.d };
                                let dims = format!("{:.2} x {:.2} x {:.2}", dx, dy, dz);
                                let rows = st.upsert_bom_item(&m.name, &m.category, &dims, &m.bom_feats_str());
                                if open_grid && st.find_engine_exe("GridCraft").is_some() {
                                    let bom_path = st.bom_file();
                                    st.launch_or_dock("GridCraft", Some(bom_path));
                                }
                                let s = st.status_json();
                                send_js(&webview, &s);
                                send_js(&webview, &json!({"type": "toast", "msg": format!("Project BOM updated ({} parts)", rows)}).to_string());
                            } else {
                                send_js(&webview, &json!({"type": "toast", "msg": "Load a .STEP or .STL part first"}).to_string());
                            }
                        }
                    }
                    "openDxfDialog" => {
                        if let Ok(st) = state.lock() { st.hide_all_except(""); }
                        if let Some(path) = rfd::FileDialog::new()
                            .set_title("Open .DXF / .DWG in CADCraft")
                            .add_filter("2D CAD Drawings", &["dxf", "dwg", "DXF", "DWG"])
                            .pick_file()
                        {
                            if let Ok(mut st) = state.lock() {
                                let dest = st.import_file_into_project(&path).unwrap_or(path);
                                st.launch_or_dock("CADCraft", Some(dest));
                                let s = st.status_json();
                                send_js(&webview, &s);
                            }
                        } else if let Ok(mut st) = state.lock() {
                            st.sync_active_docked(true);
                        }
                    }
                    "saveFile" => {
                        let fname = v.get("filename").and_then(|x| x.as_str()).unwrap_or("export.txt");
                        let content = v.get("content").and_then(|x| x.as_str()).unwrap_or("");
                        if let Ok(st) = state.lock() { st.hide_all_except(""); }
                        if let Some(path) = rfd::FileDialog::new().set_file_name(fname).save_file() {
                            let _ = fs::write(&path, content);
                            if let Ok(st) = state.lock() {
                                let _ = st.refresh_ledger();
                                let s = st.status_json();
                                send_js(&webview, &s);
                            }
                        }
                        if let Ok(mut st) = state.lock() { st.sync_active_docked(true); }
                    }
                    "launchEngine" => {
                        let eng = v.get("engine").and_then(|x| x.as_str()).unwrap_or("");
                        let fname = v.get("filename").and_then(|x| x.as_str());
                        let content = v.get("content").and_then(|x| x.as_str());
                        if let Ok(mut st) = state.lock() {
                            let mut out_path = None;
                            if let (Some(f), Some(c)) = (fname, content) {
                                if !f.is_empty() && !c.is_empty() {
                                    out_path = Some(st.save_output_to_project(eng, f, c));
                                }
                            }
                            st.launch_or_dock(eng, out_path);
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    _ => {}
                }
            }
            Event::UserEvent(UserEvent::VecIpc(raw)) => {
                let Ok(v) = serde_json::from_str::<Value>(&raw) else { return; };
                let msg_type = v.get("type").and_then(|t| t.as_str()).unwrap_or("");
                match msg_type {
                    "dragVec" => { let _ = vec_window.drag_window(); }
                    "hideVec" => {
                        if let Ok(mut st) = state.lock() { st.vec_visible = false; }
                        vec_window.set_visible(false);
                    }
                    "vecToCADCraft" => {
                        let fname = v.get("filename").and_then(|x| x.as_str()).unwrap_or("traced_image.dxf");
                        let content = v.get("content").and_then(|x| x.as_str()).unwrap_or("");
                        if let Ok(mut st) = state.lock() {
                            st.vec_visible = false;
                            vec_window.set_visible(false);
                            let p = st.save_output_to_project("CADCraft", fname, content);
                            st.launch_or_dock("CADCraft", Some(p));
                            let s = st.status_json();
                            send_js(&webview, &s);
                        }
                    }
                    "vecSaveSvg" => {
                        let fname = v.get("filename").and_then(|x| x.as_str()).unwrap_or("traced_image.svg");
                        let content = v.get("content").and_then(|x| x.as_str()).unwrap_or("");
                        if let Ok(st) = state.lock() {
                            let _ = st.save_output_to_project("CADCraft", fname, content);
                            let s = st.status_json();
                            send_js(&webview, &s);
                            let toast = json!({"type": "toast", "msg": format!("Saved {} into project 2d/ folder", fname)}).to_string();
                            send_js(&webview, &toast);
                        }
                    }
                    _ => {}
                }
            }
            Event::UserEvent(UserEvent::NotesIpc(raw)) => {
                let Ok(v) = serde_json::from_str::<Value>(&raw) else { return; };
                let msg_type = v.get("type").and_then(|t| t.as_str()).unwrap_or("");
                match msg_type {
                    "notesReady" => {
                        if let Ok(st) = state.lock() {
                            push_project_notes(&st, &notes_webview);
                        }
                    }
                    "saveNotes" => {
                        if let (Ok(st), Some(arr)) = (state.lock(), v.get("notes")) {
                            if let Ok(txt) = serde_json::to_string_pretty(arr) {
                                let _ = fs::write(st.notes_file(), txt);
                            }
                        }
                    }
                    "dragNotes" => {
                        let _ = notes_window.drag_window();
                    }
                    "setNotesPinned" => {
                        let pinned = v.get("pinned").and_then(|p| p.as_bool()).unwrap_or(true);
                        notes_window.set_always_on_top(pinned);
                    }
                    "hideNotes" => {
                        if let Ok(mut st) = state.lock() { st.notes_visible = false; }
                        notes_window.set_visible(false);
                    }
                    _ => {}
                }
            }
            _ => {}
        }
        }));
    });
}
