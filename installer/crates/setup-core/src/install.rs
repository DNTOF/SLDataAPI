// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::path::PathBuf;

use crate::catalog::{self, Component, Destination};
use crate::checksum;
use crate::config::{self, ConfigBootstrapResult};
use crate::error::{Error, Result};
use crate::i18n::Lang;
use crate::locate::{self, LabApiLayout};
use crate::path_guard;
use crate::payload::PayloadSource;

#[derive(Debug, Clone)]
pub struct InstallRequest {
    pub layout: LabApiLayout,
    pub components: Vec<&'static Component>,
    pub prefer15: bool,
    pub force_overwrite: bool,
    pub overwrite_config: bool,
    pub lang: Lang,
}

#[derive(Debug, Clone)]
pub struct InstallProgress {
    pub current: usize,
    pub total: usize,
    pub label: String,
}

#[derive(Debug, Clone)]
pub struct InstallResult {
    pub layout: LabApiLayout,
    pub installed_files: Vec<PathBuf>,
    pub warnings: Vec<String>,
    pub config: ConfigBootstrapResult,
    pub checklist: Vec<String>,
}

pub fn install<F>(
    source: &mut dyn PayloadSource,
    request: &InstallRequest,
    mut on_progress: F,
) -> Result<InstallResult>
where
    F: FnMut(InstallProgress),
{
    let layout = &request.layout;
    ensure_layout_safe(layout)?;
    fs::create_dir_all(&layout.plugins_dir)?;
    path_guard::ensure_no_reparse_points(&layout.labapi_root, &layout.plugins_dir)?;

    let module_dir = locate::resolve_module_install_dir(layout);
    if request
        .components
        .iter()
        .any(|c| c.destination == Destination::ModulesDir)
    {
        fs::create_dir_all(&module_dir)?;
        path_guard::ensure_no_reparse_points(&layout.labapi_root, &module_dir)?;
    }

    let mut installed = Vec::new();
    let total = request.components.len() + catalog::DEPENDENCIES.len();
    for (index, component) in request.components.iter().enumerate() {
        on_progress(InstallProgress {
            current: index,
            total,
            label: component.file_name.to_string(),
        });
        let payload = source.get(component, request.prefer15)?;
        let dest_dir = if component.destination == Destination::ModulesDir {
            module_dir.clone()
        } else {
            layout.plugins_dir.clone()
        };
        path_guard::ensure_safe_file_name(component.file_name)?;
        let dest = dest_dir.join(component.file_name);
        path_guard::ensure_under_root(&layout.labapi_root, &dest, component.file_name)?;
        write_plugin_file(layout, &dest, &payload.bytes, request.force_overwrite)?;
        installed.push(dest);
        on_progress(InstallProgress {
            current: index + 1,
            total,
            label: component.file_name.to_string(),
        });
    }

    fs::create_dir_all(&layout.dependencies_dir)?;
    path_guard::ensure_no_reparse_points(&layout.labapi_root, &layout.dependencies_dir)?;
    let mut kept_dependencies = Vec::new();
    for (offset, dependency) in catalog::DEPENDENCIES.iter().enumerate() {
        let index = request.components.len() + offset;
        on_progress(InstallProgress {
            current: index,
            total,
            label: dependency.file_name.to_string(),
        });
        path_guard::ensure_safe_file_name(dependency.file_name)?;
        let dest = layout.dependencies_dir.join(dependency.file_name);
        path_guard::ensure_under_root(&layout.labapi_root, &dest, dependency.file_name)?;
        if dest.exists() && !request.force_overwrite {
            if path_guard::is_reparse_point(&dest) {
                return Err(Error::new("目标依赖文件是符号链接，已拒绝覆盖。"));
            }
            kept_dependencies.push(dependency.file_name);
        } else {
            let payload = source.get_dependency(dependency)?;
            write_plugin_file(layout, &dest, &payload.bytes, request.force_overwrite)?;
            installed.push(dest);
        }
        on_progress(InstallProgress {
            current: index + 1,
            total,
            label: dependency.file_name.to_string(),
        });
    }

    let mut warnings = Vec::new();
    check_dependencies(layout, &mut warnings);
    let config = config::prepare(layout, request.overwrite_config)?;
    let mut checklist = build_checklist(layout, &request.components, &config, &warnings, request.lang);
    if !kept_dependencies.is_empty() {
        checklist.push(if request.lang == Lang::Zh {
            format!(
                "已保留现有依赖文件，未覆盖：{}。",
                kept_dependencies.join("、")
            )
        } else {
            format!(
                "Existing dependency files were kept and not overwritten: {}.",
                kept_dependencies.join(", ")
            )
        });
    }
    Ok(InstallResult {
        layout: layout.clone(),
        installed_files: installed,
        warnings,
        config,
        checklist,
    })
}

pub fn build_checklist(
    layout: &LabApiLayout,
    components: &[&Component],
    config: &ConfigBootstrapResult,
    warnings: &[String],
    lang: Lang,
) -> Vec<String> {
    let zh = lang == Lang::Zh;
    let mut lines = vec![
        if zh {
            "安装已完成。请重启 SCP:SL 专用服务器后再检查：".into()
        } else {
            "Install finished. Restart the SCP:SL dedicated server, then check:".into()
        },
        if zh {
            "1. 启动日志中出现 SLDataAPI，且没有插件加载失败。".into()
        } else {
            "1. Startup logs show SLDataAPI with no plugin load failure.".into()
        },
        format!(
            "{}{}",
            if zh { "2. 配置目录：" } else { "2. Config directory: " },
            layout.plugin_config_dir.display()
        ),
        format!(
            "{}{}",
            if zh { "3. 插件目录：" } else { "3. Plugin directory: " },
            layout.plugins_dir.display()
        ),
    ];
    if config.wrote_token_file {
        lines.push(if zh {
            format!(
                "4. 数据口令已写入配置，并另存到本机文件（安装器不会在屏幕上显示口令）：{} 。阅读后请删除该文件。",
                config.token_file_path.display()
            )
        } else {
            format!(
                "4. The data token was written to config and a local file (the installer does not print it): {}. Delete that file after reading.",
                config.token_file_path.display()
            )
        });
    } else if config.config_already_existed {
        lines.push(if zh {
            "4. 已保留现有 config.yml。若 verify_token 仍是出厂默认值，数据口会保持关闭，请改成强随机值后重启。".into()
        } else {
            "4. Existing config.yml was kept. If verify_token is still the factory default, the data port stays closed until you set a strong value and restart.".into()
        });
    } else {
        lines.push(if zh {
            "4. 请确认 config.yml 中的 verify_token 已是强随机值。".into()
        } else {
            "4. Confirm verify_token in config.yml is a strong random value.".into()
        });
    }
    lines.push(if zh {
        "5. 防火墙放行 http_port（默认 8081）。".into()
    } else {
        "5. Open http_port in the firewall (default 8081).".into()
    });
    lines.push(if zh {
        "6. 若要远程控制：在服务器本地控制台执行 sldataapi apikey create <id> admin，并把 control_enabled 设为 true 后重启。".into()
    } else {
        "6. For remote control: run sldataapi apikey create <id> admin on the local server console, set control_enabled to true, then restart.".into()
    });
    lines.push(if zh {
        "7. 危险区、录音、举报默认保持关闭，确认需要后再打开。".into()
    } else {
        "7. Danger zone, recording, and reports stay off until you enable them.".into()
    });
    if components.iter().any(|c| c.id == "echo") {
        lines.push(if zh {
            "8. 已安装 EchoExpress。请在其配置中设置 access_token，默认不允许匿名访问。语音端口默认 8082。".into()
        } else {
            "8. EchoExpress was installed. Set access_token in its config; anonymous access stays off. Voice port default is 8082.".into()
        });
    }
    if components.iter().any(|c| c.id == "hitinf") {
        lines.push(if zh {
            "9. 已安装 HitINF。安装器会把 0Harmony.dll 写入依赖目录；若该文件原先已存在且未选择覆盖，则保留原文件。".into()
        } else {
            "9. HitINF was installed. The installer writes 0Harmony.dll into the dependencies directory, or keeps the existing file unless overwrite was selected.".into()
        });
    }
    for warning in warnings {
        lines.push(format!("{}{warning}", if zh { "注意：" } else { "Note: " }));
    }
    lines
}

fn ensure_layout_safe(layout: &LabApiLayout) -> Result<()> {
    path_guard::ensure_no_reparse_points(&layout.labapi_root, &layout.labapi_root)?;
    path_guard::ensure_under_root(&layout.labapi_root, &layout.plugins_dir, "插件目录")?;
    path_guard::ensure_under_root(&layout.labapi_root, &layout.modules_dir, "模块目录")?;
    path_guard::ensure_under_root(&layout.labapi_root, &layout.plugin_config_dir, "配置目录")?;
    path_guard::ensure_under_root(&layout.labapi_root, &layout.dependencies_dir, "依赖目录")?;
    Ok(())
}

fn write_plugin_file(
    layout: &LabApiLayout,
    dest: &std::path::Path,
    bytes: &[u8],
    force: bool,
) -> Result<()> {
    path_guard::ensure_no_reparse_points(&layout.labapi_root, dest)?;
    if dest.exists() {
        if path_guard::is_reparse_point(dest) {
            return Err(Error::new("目标插件文件是符号链接，已拒绝覆盖。"));
        }
        if !force {
            return Err(Error::new(format!(
                "目标已存在：{}。如需覆盖请选择覆盖。",
                dest.file_name().and_then(|s| s.to_str()).unwrap_or("dll")
            )));
        }
        let bak = dest.with_extension("dll.bak");
        path_guard::ensure_no_reparse_points(&layout.labapi_root, &bak)?;
        fs::copy(dest, bak)?;
    }
    config::write_restricted_file(&layout.labapi_root, dest, bytes)?;
    let actual = checksum::sha256_file(dest)?;
    let expected = checksum::sha256_hex(bytes);
    if !checksum::equals_hex(&actual, &expected) {
        return Err(Error::new("写入后的文件校验失败。"));
    }
    Ok(())
}

fn check_dependencies(layout: &LabApiLayout, warnings: &mut Vec<String>) {
    let harmony = layout.dependencies_dir.join("0Harmony.dll");
    let newtonsoft = layout.dependencies_dir.join("Newtonsoft.Json.dll");
    if !harmony.is_file() {
        warnings.push(format!(
            "未找到依赖 0Harmony.dll，预期位置：{}。缺少时插件可能无法加载。",
            harmony.display()
        ));
    }
    if !newtonsoft.is_file() {
        warnings.push(format!(
            "未找到依赖 Newtonsoft.Json.dll，预期位置：{}。缺少时插件可能无法加载。",
            newtonsoft.display()
        ));
    }
}
