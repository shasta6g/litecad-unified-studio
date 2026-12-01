use serde::Serialize;
use serde_json::json;
use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::Path;

#[derive(Clone, Serialize)]
pub struct RecognizedHole {
    pub diameter: f64,
    pub center: [f64; 3],
    pub axis: [f64; 3],
}

#[derive(Clone)]
pub struct ActiveModel {
    pub source_path: String,
    pub name: String,
    pub category: String,
    pub w: f64,
    pub h: f64,
    pub d: f64,
    pub faces: usize,
    pub planes: usize,
    pub cylinders: usize,
    pub cones: usize,
    pub tori: usize,
    pub spheres: usize,
    pub inner_cutouts: usize,
    pub triangles_count: usize,
    pub hole_diameters: Vec<String>,
    pub recognized_holes: Vec<RecognizedHole>,
    pub edges: Vec<([f64; 3], [f64; 3])>,
    pub tris: Vec<([f64; 3], [f64; 3], [f64; 3])>,
}

#[derive(Serialize)]
pub struct ModelSummary {
    pub name: String,
    pub category: String,
    pub w: f64,
    pub h: f64,
    pub d: f64,
    pub meta: String,
    pub feats: Vec<String>,
    pub is_step: bool,
}

impl ActiveModel {
    pub fn summary(&self) -> ModelSummary {
        let is_step = self.faces > 0;
        let meta = if is_step {
            format!(
                "{:.2} × {:.2} × {:.2} mm · {} faces ({} Planes, {} Cyl, {} Cones, {} Tori, {} Cutouts)",
                self.w, self.h, self.d, self.faces, self.planes, self.cylinders, self.cones, self.tori, self.inner_cutouts
            )
        } else {
            format!(
                "{:.2} × {:.2} × {:.2} mm · {} triangles",
                self.w, self.h, self.d, self.triangles_count
            )
        };
        let mut feats = Vec::new();
        if is_step {
            feats.push(format!("Base Extrude Boss ({:.2} × {:.2} × {:.2} mm)", self.w, self.h, self.d));
            if self.cones > 0 {
                feats.push(format!("Chamfers / Countersinks ({} conical faces)", self.cones));
            }
            if self.tori > 0 {
                feats.push(format!("Fillets / Rounds ({} toroidal faces)", self.tori));
            }
            for dia in self.hole_diameters.iter().take(12) {
                feats.push(format!("Cylindrical Feature Ø{} mm", dia));
            }
        }
        ModelSummary {
            name: self.name.clone(),
            category: self.category.clone(),
            w: (self.w * 100.0).round() / 100.0,
            h: (self.h * 100.0).round() / 100.0,
            d: (self.d * 100.0).round() / 100.0,
            meta,
            feats,
            is_step,
        }
    }

    pub fn bom_feats_str(&self) -> String {
        if self.faces > 0 {
            format!(
                "{} B-Rep faces ({}P/{}C/{}Co/{}T)",
                self.faces, self.planes, self.cylinders, self.cones, self.tori
            )
        } else {
            format!("{} triangles", self.triangles_count)
        }
    }

    /// Generates a native SolidCraft parametric command script (JSON) with named parameters,
    /// base sketch + extrude boss, and recognized cylindrical hole/bore cuts that solidcraft-cli
    /// compiles directly into an editable `.sc` parametric design file.
    pub fn to_solidcraft_parametric_script(&self, tx: f64, ty: f64, tz: f64) -> String {
        let w = if tx > 0.0 { tx } else { self.w.max(1.0) };
        let h = if ty > 0.0 { ty } else { self.h.max(1.0) };
        let d = if tz > 0.0 { tz } else { self.d.max(1.0) };
        let stem = Path::new(&self.name)
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("ParametricPart");

        let mut cmds = vec![
            json!({"command": "sketch.create", "params": {"plane": "XY"}}),
            json!({
                "command": "sketch.rectangle.two_point",
                "params": {"p0": [-w * 0.5, -d * 0.5], "p1": [w * 0.5, d * 0.5]}
            }),
            json!({"command": "sketch.finish", "params": {}}),
            json!({
                "command": "solid.extrude",
                "params": {
                    "distance": format!("{:.3} mm", h),
                    "body_name": stem
                }
            }),
        ];

        // Add recognized Z/Y-aligned through-holes as parametric sketch circles + cut extrudes
        let mut added_holes = 0usize;
        for hole in &self.recognized_holes {
            if added_holes >= 16 {
                break;
            }
            let r = hole.diameter * 0.5;
            if r < 0.25 || r >= w.min(d) * 0.48 {
                continue;
            }
            // Project hole center onto XY base sketch
            let cx = hole.center[0].clamp(-w * 0.45, w * 0.45);
            let cy = hole.center[2].clamp(-d * 0.45, d * 0.45);
            cmds.push(json!({"command": "sketch.create", "params": {"plane": "XY"}}));
            cmds.push(json!({
                "command": "sketch.circle.center_radius",
                "params": {"center": [cx, cy], "radius": r}
            }));
            cmds.push(json!({"command": "sketch.finish", "params": {}}));
            cmds.push(json!({
                "command": "solid.extrude",
                "params": {
                    "distance": format!("{:.3} mm", h + 2.0),
                    "operation": "cut"
                }
            }));
            added_holes += 1;
        }

        let doc = json!({
            "infinicad_feature_recognition": {
                "source": self.name,
                "dimensions_mm": [w, h, d],
                "faces": self.faces,
                "planes": self.planes,
                "cylinders": self.cylinders,
                "cones": self.cones,
                "tori": self.tori,
                "inner_cutouts": self.inner_cutouts,
                "recognized_hole_diameters_mm": self.hole_diameters
            },
            "commands": cmds
        });
        serde_json::to_string_pretty(&doc).unwrap_or_else(|_| "{\"commands\":[]}".into())
    }

    pub fn project_2d(&self, view: &str, tx: f64, ty: f64, tz: f64) -> Vec<(f64, f64, f64, f64)> {
        let sx = if self.w > 1e-6 && tx > 0.0 { tx / self.w } else { 1.0 };
        let sy = if self.h > 1e-6 && ty > 0.0 { ty / self.h } else { 1.0 };
        let sz = if self.d > 1e-6 && tz > 0.0 { tz / self.d } else { 1.0 };

        let proj = |p: [f64; 3]| -> (f64, f64) {
            let x = p[0] * sx;
            let y = p[1] * sy;
            let z = p[2] * sz;
            match view {
                "front" => (x, y),
                "right" => (-z, y),
                _ => (x, -z),
            }
        };

        let mut segs = Vec::new();
        let mut seen = HashSet::new();

        let mut push_edge = |a: [f64; 3], b: [f64; 3]| {
            let (x1, y1) = proj(a);
            let (x2, y2) = proj(b);
            if ((x2 - x1).hypot(y2 - y1)) < 0.12 {
                return;
            }
            let k1 = ((x1 * 10.0).round() as i64, (y1 * 10.0).round() as i64);
            let k2 = ((x2 * 10.0).round() as i64, (y2 * 10.0).round() as i64);
            let key = if k1 <= k2 { (k1, k2) } else { (k2, k1) };
            if seen.insert(key) {
                segs.push((x1, y1, x2, y2));
            }
        };

        if !self.edges.is_empty() {
            for &(a, b) in &self.edges {
                push_edge(a, b);
            }
        } else {
            for &(a, b, c) in &self.tris {
                push_edge(a, b);
                push_edge(b, c);
                push_edge(c, a);
            }
        }
        segs
    }

    pub fn to_dxf(&self, view: &str, tx: f64, ty: f64, tz: f64) -> String {
        let segs = self.project_2d(view, tx, ty, tz);
        let mut out = String::from("0\nSECTION\n2\nENTITIES\n");
        for (x1, y1, x2, y2) in segs {
            out.push_str(&format!(
                "0\nLINE\n8\n0\n10\n{:.4}\n20\n{:.4}\n11\n{:.4}\n21\n{:.4}\n",
                x1, y1, x2, y2
            ));
        }
        out.push_str("0\nENDSEC\n0\nEOF\n");
        out
    }

    pub fn to_svg(&self, view: &str, tx: f64, ty: f64, tz: f64) -> String {
        let segs = self.project_2d(view, tx, ty, tz);
        if segs.is_empty() {
            return "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10mm\" height=\"10mm\"></svg>".into();
        }
        let mut x1 = f64::MAX;
        let mut y1 = f64::MAX;
        let mut x2 = f64::MIN;
        let mut y2 = f64::MIN;
        for &(a, b, c, d) in &segs {
            x1 = x1.min(a).min(c);
            y1 = y1.min(b).min(d);
            x2 = x2.max(a).max(c);
            y2 = y2.max(b).max(d);
        }
        let w = (x2 - x1) + 8.0;
        let h = (y2 - y1) + 8.0;
        let mut out = format!(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{:.2}mm\" height=\"{:.2}mm\" viewBox=\"0 0 {:.2} {:.2}\">\n",
            w, h, w, h
        );
        for (a, b, c, d) in segs {
            out.push_str(&format!(
                "  <line x1=\"{:.3}\" y1=\"{:.3}\" x2=\"{:.3}\" y2=\"{:.3}\" stroke=\"#000\" stroke-width=\"0.25\"/>\n",
                a - x1 + 4.0,
                y2 - b + 4.0,
                c - x1 + 4.0,
                y2 - d + 4.0
            ));
        }
        out.push_str("</svg>\n");
        out
    }

    pub fn to_scaled_stl(&self, tx: f64, ty: f64, tz: f64) -> String {
        let sx = if self.w > 1e-6 && tx > 0.0 { tx / self.w } else { 1.0 };
        let sy = if self.h > 1e-6 && ty > 0.0 { ty / self.h } else { 1.0 };
        let sz = if self.d > 1e-6 && tz > 0.0 { tz / self.d } else { 1.0 };

        let mut out = String::from("solid InfiniCAD\n");
        for &(a, b, c) in &self.tris {
            let va = [a[0] * sx, a[1] * sy, a[2] * sz];
            let vb = [b[0] * sx, b[1] * sy, b[2] * sz];
            let vc = [c[0] * sx, c[1] * sy, c[2] * sz];
            let u = [vb[0] - va[0], vb[1] - va[1], vb[2] - va[2]];
            let v = [vc[0] - va[0], vc[1] - va[1], vc[2] - va[2]];
            let nx = u[1] * v[2] - u[2] * v[1];
            let ny = u[2] * v[0] - u[0] * v[2];
            let nz = u[0] * v[1] - u[1] * v[0];
            let len = (nx * nx + ny * ny + nz * nz).sqrt().max(1e-9);
            out.push_str(&format!(
                "  facet normal {:.5} {:.5} {:.5}\n    outer loop\n      vertex {:.4} {:.4} {:.4}\n      vertex {:.4} {:.4} {:.4}\n      vertex {:.4} {:.4} {:.4}\n    endloop\n  endfacet\n",
                nx / len, ny / len, nz / len,
                va[0], va[1], va[2],
                vb[0], vb[1], vb[2],
                vc[0], vc[1], vc[2]
            ));
        }
        out.push_str("endsolid InfiniCAD\n");
        out
    }
}

pub fn analyze_file(path: &Path) -> Result<ActiveModel, String> {
    let source_path = path.to_string_lossy().to_string();
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("model")
        .to_string();
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or("")
        .to_lowercase();
    let bytes = fs::read(path).map_err(|e| format!("Failed to read file: {}", e))?;
    let mut m = if ext == "stl" {
        parse_stl(&bytes, name)?
    } else {
        let text = String::from_utf8_lossy(&bytes);
        parse_step(&text, name)?
    };
    m.source_path = source_path;
    Ok(m)
}

fn extract_refs(s: &str) -> Vec<u32> {
    let mut refs = Vec::new();
    let b = s.as_bytes();
    let mut i = 0;
    while i < b.len() {
        if b[i] == b'#' {
            i += 1;
            let start = i;
            while i < b.len() && b[i].is_ascii_digit() {
                i += 1;
            }
            if i > start {
                if let Ok(id) = s[start..i].parse::<u32>() {
                    refs.push(id);
                }
            }
        } else {
            i += 1;
        }
    }
    refs
}

fn extract_3_floats_in_parens(s: &str) -> Option<[f64; 3]> {
    let open = s.find('(')?;
    let close = s[open + 1..].find(')')? + open + 1;
    let inner = &s[open + 1..close];
    let nums: Vec<f64> = inner
        .split(',')
        .filter_map(|p| p.trim().parse::<f64>().ok())
        .collect();
    if nums.len() >= 3 {
        Some([nums[0], nums[1], nums[2]])
    } else {
        None
    }
}

fn strip_step_comments(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let b = input.as_bytes();
    let mut i = 0;
    while i < b.len() {
        if i + 1 < b.len() && b[i] == b'/' && b[i + 1] == b'*' {
            i += 2;
            while i + 1 < b.len() && !(b[i] == b'*' && b[i + 1] == b'/') {
                i += 1;
            }
            i += 2;
        } else if b[i] == b'\r' || b[i] == b'\n' {
            out.push(' ');
            i += 1;
        } else {
            out.push(b[i] as char);
            i += 1;
        }
    }
    out
}

pub fn parse_step(raw: &str, name: String) -> Result<ActiveModel, String> {
    let clean = strip_step_comments(raw);
    let mut pts: HashMap<u32, [f64; 3]> = HashMap::new();
    let mut dirs: HashMap<u32, [f64; 3]> = HashMap::new();
    let mut axes: HashMap<u32, (u32, u32)> = HashMap::new();
    let mut verts: HashMap<u32, u32> = HashMap::new();
    let mut ecs: HashMap<u32, (u32, u32)> = HashMap::new();
    let mut oes: HashMap<u32, (u32, bool)> = HashMap::new();
    let mut loops: HashMap<u32, Vec<u32>> = HashMap::new();
    let mut outer_bounds: HashMap<u32, u32> = HashMap::new();
    let mut faces_bounds: Vec<Vec<u32>> = Vec::new();
    let mut raw_cyls: Vec<(u32, f64)> = Vec::new();

    let mut planes = 0usize;
    let mut cylinders = 0usize;
    let mut cones = 0usize;
    let mut tori = 0usize;
    let mut spheres = 0usize;
    let mut inner_cutouts = 0usize;

    for stmt in clean.split(';') {
        let s = stmt.trim();
        if !s.starts_with('#') {
            continue;
        }
        let Some(eq) = s.find('=') else { continue; };
        let Ok(id) = s[1..eq].trim().parse::<u32>() else { continue; };
        let rhs = s[eq + 1..].trim();
        let Some(lp) = rhs.find('(') else { continue; };
        let Some(rp) = rhs.rfind(')') else { continue; };
        let ty = rhs[..lp].trim();
        let args = &rhs[lp + 1..rp];

        match ty {
            "CARTESIAN_POINT" => {
                if let Some(p) = extract_3_floats_in_parens(args) {
                    pts.insert(id, p);
                }
            }
            "DIRECTION" => {
                if let Some(d) = extract_3_floats_in_parens(args) {
                    dirs.insert(id, d);
                }
            }
            "AXIS2_PLACEMENT_3D" => {
                let r = extract_refs(args);
                if r.len() >= 2 {
                    axes.insert(id, (r[0], r[1]));
                }
            }
            "VERTEX_POINT" => {
                if let Some(&r) = extract_refs(args).first() {
                    verts.insert(id, r);
                }
            }
            "EDGE_CURVE" => {
                let r = extract_refs(args);
                if r.len() >= 2 {
                    ecs.insert(id, (r[0], r[1]));
                }
            }
            "ORIENTED_EDGE" => {
                if let Some(&r) = extract_refs(args).first() {
                    let same = !args.contains(".F.");
                    oes.insert(id, (r, same));
                }
            }
            "EDGE_LOOP" => {
                loops.insert(id, extract_refs(args));
            }
            "FACE_OUTER_BOUND" => {
                if let Some(&r) = extract_refs(args).first() {
                    outer_bounds.insert(id, r);
                }
            }
            "FACE_BOUND" => {
                inner_cutouts += 1;
            }
            "PLANE" => {
                planes += 1;
            }
            "CYLINDRICAL_SURFACE" => {
                cylinders += 1;
                let refs = extract_refs(args);
                if let (Some(&ax_id), Some(last)) = (refs.first(), args.rsplit(',').next()) {
                    if let Ok(rad) = last.trim().parse::<f64>() {
                        if rad > 1e-4 && rad < 1e5 {
                            raw_cyls.push((ax_id, rad));
                        }
                    }
                }
            }
            "CONICAL_SURFACE" => {
                cones += 1;
            }
            "TOROIDAL_SURFACE" => {
                tori += 1;
            }
            "SPHERICAL_SURFACE" => {
                spheres += 1;
            }
            "ADVANCED_FACE" => {
                let r = extract_refs(args);
                if r.len() >= 2 {
                    faces_bounds.push(r[..r.len() - 1].to_vec());
                }
            }
            _ => {}
        }
    }

    let mut bbox_pts: Vec<[f64; 3]> = verts
        .values()
        .filter_map(|pid| pts.get(pid).copied())
        .collect();
    if bbox_pts.is_empty() {
        bbox_pts = pts.values().copied().collect();
    }
    if bbox_pts.is_empty() {
        return Err("No 3D coordinates found in STEP file".into());
    }

    let mut mn = [f64::MAX; 3];
    let mut mx = [f64::MIN; 3];
    for p in &bbox_pts {
        for k in 0..3 {
            mn[k] = mn[k].min(p[k]);
            mx[k] = mx[k].max(p[k]);
        }
    }
    let w = (mx[0] - mn[0]).max(0.0);
    let h = (mx[1] - mn[1]).max(0.0);
    let d = (mx[2] - mn[2]).max(0.0);
    let cx = (mn[0] + mx[0]) * 0.5;
    let cz = (mn[2] + mx[2]) * 0.5;
    let xf = |p: [f64; 3]| [p[0] - cx, p[1] - mn[1], p[2] - cz];

    let mut edges = Vec::new();
    let mut tris = Vec::new();
    for bounds in &faces_bounds {
        let Some(&ob_id) = bounds.iter().find(|b| outer_bounds.contains_key(b)) else {
            continue;
        };
        let Some(&loop_id) = outer_bounds.get(&ob_id) else { continue; };
        let Some(oe_list) = loops.get(&loop_id) else { continue; };
        let poly: Vec<[f64; 3]> = oe_list
            .iter()
            .filter_map(|oe_id| {
                let &(ec_id, same) = oes.get(oe_id)?;
                let &(v1, v2) = ecs.get(&ec_id)?;
                let pt_id = verts.get(if same { &v1 } else { &v2 })?;
                pts.get(pt_id).map(|&p| xf(p))
            })
            .collect();
        if poly.len() >= 2 {
            for i in 0..poly.len() {
                edges.push((poly[i], poly[(i + 1) % poly.len()]));
            }
            for i in 1..poly.len().saturating_sub(1) {
                tris.push((poly[0], poly[i], poly[i + 1]));
            }
        }
    }

    // Deduplicate cylindrical features (diameter + axis center)
    let mut unique_dias: Vec<f64> = Vec::new();
    let mut recognized_holes: Vec<RecognizedHole> = Vec::new();
    for (ax_id, rad) in raw_cyls {
        let dia = (rad * 2.0 * 100.0).round() / 100.0;
        if !unique_dias.iter().any(|&x| (x - dia).abs() < 0.015) {
            unique_dias.push(dia);
        }
        if let Some(&(pt_id, dir_id)) = axes.get(&ax_id) {
            if let Some(&raw_pt) = pts.get(&pt_id) {
                let c = xf(raw_pt);
                let ax = dirs.get(&dir_id).copied().unwrap_or([0.0, 1.0, 0.0]);
                let dup = recognized_holes.iter().any(|h| {
                    (h.diameter - dia).abs() < 0.05
                        && (h.center[0] - c[0]).abs() < 0.2
                        && (h.center[2] - c[2]).abs() < 0.2
                });
                if !dup {
                    recognized_holes.push(RecognizedHole {
                        diameter: dia,
                        center: c,
                        axis: ax,
                    });
                }
            }
        }
    }
    unique_dias.sort_by(|a, b| b.partial_cmp(a).unwrap_or(std::cmp::Ordering::Equal));
    let hole_diameters = unique_dias.into_iter().map(|d| format!("{:.2}", d)).collect();

    Ok(ActiveModel {
        source_path: String::new(),
        name,
        category: "3D CAD (STEP)".into(),
        w,
        h,
        d,
        faces: faces_bounds.len(),
        planes,
        cylinders,
        cones,
        tori,
        spheres,
        inner_cutouts,
        triangles_count: tris.len(),
        hole_diameters,
        recognized_holes,
        edges,
        tris,
    })
}

pub fn parse_stl(bytes: &[u8], name: String) -> Result<ActiveModel, String> {
    let mut tris: Vec<([f64; 3], [f64; 3], [f64; 3])> = Vec::new();
    let is_binary = if bytes.len() >= 84 {
        let count = u32::from_le_bytes([bytes[80], bytes[81], bytes[82], bytes[83]]) as usize;
        let expected = 84usize.saturating_add(count.saturating_mul(50));
        count > 0 && (bytes.len() == expected || (bytes.len() > expected && !bytes.starts_with(b"solid")))
    } else {
        false
    };

    if is_binary {
        let count = u32::from_le_bytes([bytes[80], bytes[81], bytes[82], bytes[83]]) as usize;
        let rf = |off: usize| -> f64 {
            f32::from_le_bytes([bytes[off], bytes[off + 1], bytes[off + 2], bytes[off + 3]]) as f64
        };
        for i in 0..count {
            let base = 84 + i * 50;
            if base + 50 > bytes.len() {
                break;
            }
            let a = [rf(base + 12), rf(base + 16), rf(base + 20)];
            let b = [rf(base + 24), rf(base + 28), rf(base + 32)];
            let c = [rf(base + 36), rf(base + 40), rf(base + 44)];
            tris.push((a, b, c));
        }
    } else {
        let text = String::from_utf8_lossy(bytes);
        let mut verts: Vec<[f64; 3]> = Vec::new();
        for line in text.lines() {
            let t = line.trim();
            if let Some(rest) = t.strip_prefix("vertex") {
                let nums: Vec<f64> = rest
                    .split_whitespace()
                    .filter_map(|w| w.parse::<f64>().ok())
                    .collect();
                if nums.len() >= 3 {
                    verts.push([nums[0], nums[1], nums[2]]);
                }
            }
        }
        for chunk in verts.chunks_exact(3) {
            tris.push((chunk[0], chunk[1], chunk[2]));
        }
    }

    if tris.is_empty() {
        return Err("No triangles found in STL file".into());
    }

    let mut mn = [f64::MAX; 3];
    let mut mx = [f64::MIN; 3];
    for &(a, b, c) in &tris {
        for p in [a, b, c] {
            for k in 0..3 {
                mn[k] = mn[k].min(p[k]);
                mx[k] = mx[k].max(p[k]);
            }
        }
    }
    let w = (mx[0] - mn[0]).max(0.0);
    let h = (mx[1] - mn[1]).max(0.0);
    let d = (mx[2] - mn[2]).max(0.0);
    let cx = (mn[0] + mx[0]) * 0.5;
    let cz = (mn[2] + mx[2]) * 0.5;
    for (a, b, c) in &mut tris {
        for p in [a, b, c] {
            p[0] -= cx;
            p[1] -= mn[1];
            p[2] -= cz;
        }
    }
    let triangles_count = tris.len();

    Ok(ActiveModel {
        source_path: String::new(),
        name,
        category: "3D Mesh (STL)".into(),
        w,
        h,
        d,
        faces: 0,
        planes: 0,
        cylinders: 0,
        cones: 0,
        tori: 0,
        spheres: 0,
        inner_cutouts: 0,
        triangles_count,
        hole_diameters: Vec::new(),
        recognized_holes: Vec::new(),
        edges: Vec::new(),
        tris,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_step_parametric_feature_recognition_and_script() {
        let sample_step = r#"
ISO-10303-21;
DATA;
#1 = CARTESIAN_POINT('p1', (0.0, 0.0, 0.0));
#2 = CARTESIAN_POINT('p2', (40.0, 0.0, 0.0));
#3 = CARTESIAN_POINT('p3', (40.0, 25.0, 0.0));
#4 = CARTESIAN_POINT('p4', (0.0, 25.0, 12.5));
#5 = CARTESIAN_POINT('hole_c', (20.0, 0.0, 6.25));
#6 = DIRECTION('z', (0.0, 1.0, 0.0));
#7 = AXIS2_PLACEMENT_3D('ax', #5, #6, #6);
#11 = VERTEX_POINT('v1', #1);
#12 = VERTEX_POINT('v2', #2);
#13 = VERTEX_POINT('v3', #3);
#14 = VERTEX_POINT('v4', #4);
#21 = EDGE_CURVE('e1', #11, #12, #99, .T.);
#22 = EDGE_CURVE('e2', #12, #13, #99, .T.);
#23 = EDGE_CURVE('e3', #13, #11, #99, .T.);
#31 = ORIENTED_EDGE('oe1', *, *, #21, .T.);
#32 = ORIENTED_EDGE('oe2', *, *, #22, .T.);
#33 = ORIENTED_EDGE('oe3', *, *, #23, .T.);
#40 = EDGE_LOOP('l1', (#31, #32, #33));
#50 = FACE_OUTER_BOUND('fb1', #40, .T.);
#60 = PLANE('pl', #99);
#61 = CYLINDRICAL_SURFACE('cyl', #7, 5.0);
#70 = ADVANCED_FACE('f1', (#50), #60, .T.);
ENDSEC;
"#;
        let m = parse_step(sample_step, "bracket.STEP".into()).expect("STEP parse failed");
        assert_eq!(m.recognized_holes.len(), 1);
        assert!((m.recognized_holes[0].diameter - 10.0).abs() < 0.01);
        let script = m.to_solidcraft_parametric_script(40.0, 25.0, 12.5);
        assert!(script.contains("solid.extrude"));
        assert!(script.contains("sketch.circle.center_radius"));
        assert!(script.contains("\"operation\": \"cut\""));
    }
}
