// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::path::PathBuf;

use crate::catalog::{self, Component, Edition};
use crate::error::{Error, Result};
use crate::i18n::Lang;
use crate::install::InstallResult;
use crate::locate::{self, LabApiLayout};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Step {
    Welcome = 0,
    Locate = 1,
    Scope = 2,
    Components = 3,
    Review = 4,
    Install = 5,
    Done = 6,
}

impl Step {
    pub fn index(self) -> usize {
        self as usize
    }
}

#[derive(Debug, Clone)]
pub struct WizardState {
    pub edition: Edition,
    pub lang: Lang,
    pub step: Step,
    pub labapi_input: String,
    pub detected_labapi: Option<PathBuf>,
    pub skip_locate: bool,
    pub scope: String,
    pub selected: Vec<String>,
    pub prefer15: bool,
    pub force: bool,
    pub error: Option<String>,
    pub progress_label: String,
    pub progress_ratio: f32,
    pub result: Option<InstallResult>,
}

impl WizardState {
    pub fn new(edition: Edition) -> Self {
        let detected = locate::detect_platform_labapi();
        Self {
            edition,
            lang: Lang::Zh,
            step: Step::Welcome,
            labapi_input: detected
                .as_ref()
                .map(|p| p.display().to_string())
                .unwrap_or_default(),
            skip_locate: detected.is_some(),
            detected_labapi: detected,
            scope: "global".into(),
            selected: Vec::new(),
            prefer15: true,
            force: false,
            error: None,
            progress_label: String::new(),
            progress_ratio: 0.0,
            result: None,
        }
    }

    pub fn apply_cli_labapi(&mut self, path: &std::path::Path) {
        self.labapi_input = path.display().to_string();
        self.skip_locate = true;
    }

    pub fn visible_steps(&self) -> Vec<Step> {
        let mut steps = vec![Step::Welcome];
        if !self.skip_locate {
            steps.push(Step::Locate);
        }
        steps.extend([
            Step::Scope,
            Step::Components,
            Step::Review,
            Step::Install,
            Step::Done,
        ]);
        steps
    }

    pub fn visible_index(&self) -> usize {
        self.visible_steps()
            .iter()
            .position(|step| *step == self.step)
            .unwrap_or(0)
    }

    pub fn advance(&mut self) {
        self.step = match self.step {
            Step::Welcome if self.skip_locate => Step::Scope,
            Step::Welcome => Step::Locate,
            Step::Locate => Step::Scope,
            Step::Scope => Step::Components,
            Step::Components => Step::Review,
            Step::Review => Step::Install,
            Step::Install => Step::Done,
            Step::Done => Step::Done,
        };
    }

    pub fn retreat(&mut self) {
        self.step = match self.step {
            Step::Welcome => Step::Welcome,
            Step::Locate => Step::Welcome,
            Step::Scope if self.skip_locate => Step::Welcome,
            Step::Scope => Step::Locate,
            Step::Components => Step::Scope,
            Step::Review => Step::Components,
            Step::Install => Step::Review,
            Step::Done => Step::Done,
        };
    }

    pub fn toggle_lang(&mut self) {
        self.lang = if self.lang == Lang::Zh { Lang::En } else { Lang::Zh };
    }

    pub fn toggle_component(&mut self, id: &str) {
        if let Some(pos) = self.selected.iter().position(|s| s == id) {
            self.selected.remove(pos);
        } else {
            self.selected.push(id.to_string());
        }
    }

    pub fn confirm_locate(&self) -> Result<()> {
        let trimmed = self.labapi_input.trim();
        if trimmed.is_empty() {
            return Err(Error::new(self.lang.t(
                "请填写 LabAPI 的绝对路径。",
                "Enter the absolute LabAPI path.",
            )));
        }
        let path = PathBuf::from(trimmed);
        if !path.is_absolute() {
            return Err(Error::new(self.lang.t(
                "请填写绝对路径，例如 C:\\Users\\用户名\\AppData\\Roaming\\SCP Secret Laboratory\\LabAPI。相对路径不会被接受。",
                "Enter an absolute path, for example C:\\Users\\name\\AppData\\Roaming\\SCP Secret Laboratory\\LabAPI. Relative paths are rejected.",
            )));
        }
        self.layout()?;
        Ok(())
    }

    pub fn layout(&self) -> Result<LabApiLayout> {
        let path = if self.labapi_input.trim().is_empty() {
            None
        } else {
            Some(PathBuf::from(self.labapi_input.trim()))
        };
        locate::resolve(path.as_deref(), Some(&self.scope))
    }

    pub fn components(&self) -> Result<Vec<&'static Component>> {
        catalog::resolve_selection(&self.selected)
    }
}
