// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::path::PathBuf;

use crate::catalog::{self, Component, Edition};
use crate::error::Result;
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

    pub fn next(self) -> Self {
        match self {
            Step::Welcome => Step::Locate,
            Step::Locate => Step::Scope,
            Step::Scope => Step::Components,
            Step::Components => Step::Review,
            Step::Review => Step::Install,
            Step::Install => Step::Done,
            Step::Done => Step::Done,
        }
    }

    pub fn prev(self) -> Self {
        match self {
            Step::Welcome => Step::Welcome,
            Step::Locate => Step::Welcome,
            Step::Scope => Step::Locate,
            Step::Components => Step::Scope,
            Step::Review => Step::Components,
            Step::Install => Step::Review,
            Step::Done => Step::Done,
        }
    }
}

#[derive(Debug, Clone)]
pub struct WizardState {
    pub edition: Edition,
    pub lang: Lang,
    pub step: Step,
    pub labapi_input: String,
    pub detected_labapi: Option<PathBuf>,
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
        let detected = locate::platform_default_roots()
            .into_iter()
            .find(|p| p.is_dir() && locate::looks_like_labapi(p));
        Self {
            edition,
            lang: Lang::Zh,
            step: Step::Welcome,
            labapi_input: detected
                .as_ref()
                .map(|p| p.display().to_string())
                .unwrap_or_default(),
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
