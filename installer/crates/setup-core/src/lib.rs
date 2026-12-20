// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

pub mod catalog;
pub mod checksum;
pub mod cli;
pub mod config;
pub mod error;
pub mod http;
pub mod i18n;
pub mod install;
pub mod locate;
pub mod path_guard;
pub mod payload;
pub mod win_console;
pub mod wizard;

pub use catalog::{Component, Dependency, Edition};
pub use error::{Error, Result};
pub use i18n::Lang;
pub use install::{InstallRequest, InstallResult};
pub use locate::LabApiLayout;
pub use wizard::WizardState;
