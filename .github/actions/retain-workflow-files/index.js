// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI
// 作业步骤里的 shell 拿不到制品上传凭据，因此由本仓库本地 action 调用保留脚本。

"use strict";

const { spawnSync } = require("child_process");
const path = require("path");

function fail(message) {
  console.error(message);
  process.exit(1);
}

const token = process.env.ACTIONS_RUNTIME_TOKEN || "";
const resultsUrl = process.env.ACTIONS_RESULTS_URL || "";
if (token) {
  console.log(`::add-mask::${token}`);
}
if (!token || !resultsUrl) {
  fail("当前步骤没有制品上传凭据，未能保留制品。");
}

const name = (process.env.INPUT_NAME || "").trim();
const files = (process.env.INPUT_FILES || "")
  .split(/\r?\n/)
  .map((line) => line.trim())
  .filter(Boolean);

if (!name || files.length === 0) {
  fail("缺少制品名称或文件列表，未能保留制品。");
}

const script = path.resolve(__dirname, "..", "..", "scripts", "retain_workflow_files.py");
const result = spawnSync("python3", [script, "--name", name, ...files], {
  stdio: "inherit",
  env: process.env,
});

if (result.error) {
  fail(`无法启动制品保留脚本：${result.error.message}`);
}
process.exit(result.status === null ? 1 : result.status);
