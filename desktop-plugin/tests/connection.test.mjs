import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { copyFile, cp, mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { promisify } from "node:util";
import test from "node:test";

import { readUsage as readNativeUsage } from "./mcp-client.mjs";

const executeFile = promisify(execFile);

test("the package ships a blank preset and uses the configured server for quota reads", { skip: process.platform !== "win32" || !process.env.LUNA_TEST_PACKAGE }, async () => {
    const publicConnection = JSON.parse(await readFile(new URL("../connection.json", import.meta.url), "utf8"));
    assert.equal(publicConnection.baseUrl, "");
    const packagedConnection = JSON.parse(await readFile(join(process.env.LUNA_TEST_PACKAGE, "connection.json"), "utf8"));
    assert.deepEqual(packagedConnection, publicConnection);

    const root = await mkdtemp(join(tmpdir(), "luna-connection-"));
    const pluginRoot = join(root, "plugin");
    const normalHome = join(root, "active-codex");
    const privateHome = join(root, "OpencodeEtProxy", "LunaLimits", "codex-home");
    const inheritedKey = "synthetic-inherited-luna-key";
    const enteredKey = "synthetic-entered-luna-key";
    const requests = [];
    let rejectUsage = false;
    const provider = createServer((request, response) => {
        requests.push({ method: request.method, path: request.url, authorization: request.headers.authorization });
        if (rejectUsage) {
            response.writeHead(503, { "content-type": "application/json" });
            response.end(JSON.stringify({ error: { message: "synthetic provider unavailable" } }));
            return;
        }

        response.writeHead(200, { "content-type": "application/json" });
        response.end(JSON.stringify({ limits: [{ source: "api_key_limit", limit_type: "requests", max_value: 10, current_value: 10, remaining_value: 0 }] }));
    });
    await new Promise(resolve => provider.listen(0, "127.0.0.1", resolve));
    try {
        await mkdir(join(pluginRoot, "bin"), { recursive: true });
        await mkdir(normalHome);
        await Promise.all([
            cp(join(process.env.LUNA_TEST_PACKAGE, "ui"), join(pluginRoot, "ui"), { recursive: true }),
            cp(join(process.env.LUNA_TEST_PACKAGE, "assets"), join(pluginRoot, "assets"), { recursive: true }),
            copyFile(join(process.env.LUNA_TEST_PACKAGE, "configure.ps1"), join(pluginRoot, "configure.ps1")),
            cp(join(process.env.LUNA_TEST_PACKAGE, "bin"), join(pluginRoot, "bin"), { recursive: true })
        ]);
        const baseUrl = `http://127.0.0.1:${provider.address().port}`;
        await writeFile(join(pluginRoot, "connection.json"), JSON.stringify({ baseUrl }));
        const normalConfig = 'model_provider = "existing-provider"\r\n';
        const normalEnv = 'OTHER_VARIABLE="keep"\r\n';
        await writeFile(join(normalHome, "config.toml"), normalConfig);
        await writeFile(join(normalHome, ".env"), normalEnv);
        const overriddenNames = new Set(["CODEX_HOME", "CODEXLB_API_KEY", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "LUNA_BASE_URL", "LUNA_CODEX_HOME"]);
        const environment = Object.fromEntries(Object.entries(process.env).filter(([name]) => !overriddenNames.has(name.toUpperCase())));
        Object.assign(environment, { CODEX_HOME: normalHome, CODEXLB_API_KEY: inheritedKey, LOCALAPPDATA: root, APPDATA: root, TEMP: root, TMP: root, DOTNET_BUNDLE_EXTRACT_BASE_DIR: join(root, "bundle"), LUNA_TEST_PLUGIN_ROOT: pluginRoot, LUNA_TEST_ENTRY_KEY: enteredKey });
        assert.equal(environment.LUNA_BASE_URL, undefined);
        const readUsage = options => readNativeUsage({ ...options, pluginRoot });
        assert.equal((await readUsage({ environment })).status, "ok");

        const setupCommand = `
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
function Read-Host {
    param([string]$Prompt, [switch]$AsSecureString)
    if ($AsSecureString) {
        if ($env:LUNA_TEST_REUSE_ONLY -eq 'true') {
            throw 'Unexpected credential prompt.'
        }

        $secret = [Security.SecureString]::new()
        foreach ($character in $env:LUNA_TEST_ENTRY_KEY.ToCharArray()) {
            $secret.AppendChar($character)
        }

        $secret.MakeReadOnly()
        return $secret
    }

    return ''
}
. (Join-Path $env:LUNA_TEST_PLUGIN_ROOT 'configure.ps1')
Invoke-CustomProviderSetup
if (-not (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'OpencodeEtProxy\\LunaLimits\\codex-home\\config.toml'))) {
    throw "Setup did not create its profile. $($Error[0])"
}

if ([Environment]::GetEnvironmentVariable('CODEXLB_API_KEY', 'Process') -ne 'synthetic-inherited-luna-key') {
    throw 'Setup did not restore its process environment.'
}
`;
        const powershell = join(process.env.SystemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        const { stdout, stderr } = await executeFile(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Buffer.from(setupCommand, "utf16le").toString("base64")], { env: environment, encoding: "utf8", windowsHide: true, shell: false, timeout: 45_000, maxBuffer: 64 * 1024 });
        assert.ok(!stdout.includes(enteredKey) && !stderr.includes(enteredKey), "Masked setup must not print the entered key.");
        const savedConfig = await readFile(join(privateHome, "config.toml"), "utf8");
        assert.ok(savedConfig.includes(`base_url = "${baseUrl}"`), "Setup must save the URL from its connection.json.");
        const snapshot = await readUsage({ environment });
        assert.equal(snapshot.status, "ok");
        assert.equal(snapshot.limits[0].remaining, 0);
        const savedKeyBefore = await readFile(join(privateHome, ".env"));
        const reuseCommand = setupCommand.replace(/Invoke-CustomProviderSetup\r?\n/, "Invoke-CustomProviderSetup -ReuseSavedKey\n");
        assert.notEqual(reuseCommand, setupCommand);
        await executeFile(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Buffer.from(reuseCommand, "utf16le").toString("base64")], { env: { ...environment, LUNA_TEST_REUSE_ONLY: "true" }, encoding: "utf8", windowsHide: true, shell: false, timeout: 45_000, maxBuffer: 64 * 1024 });
        assert.deepEqual(await readFile(join(privateHome, ".env")), savedKeyBefore);
        rejectUsage = true;
        const failedReuse = await executeFile(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Buffer.from(reuseCommand, "utf16le").toString("base64")], { env: { ...environment, LUNA_TEST_REUSE_ONLY: "true" }, encoding: "utf8", windowsHide: true, shell: false, timeout: 45_000, maxBuffer: 64 * 1024 });
        assert.match(failedReuse.stdout, /Адрес провайдера обновлён/);
        assert.match(failedReuse.stdout, /Не удалось прочитать лимиты/);
        assert.equal(await readFile(join(privateHome, "config.toml"), "utf8"), savedConfig);
        assert.deepEqual(await readFile(join(privateHome, ".env")), savedKeyBefore);
        assert.deepEqual(requests, [inheritedKey, enteredKey, enteredKey, enteredKey, enteredKey].map(key => ({ method: "GET", path: "/v1/usage", authorization: `Bearer ${key}` })));
        assert.equal(await readFile(join(normalHome, "config.toml"), "utf8"), normalConfig);
        assert.equal(await readFile(join(normalHome, ".env"), "utf8"), normalEnv);
        assert.equal(environment.CODEXLB_API_KEY, inheritedKey);
    } finally {
        await new Promise(resolve => provider.close(resolve));
        assert.ok(root.startsWith(join(tmpdir(), "luna-connection-")));
        await rm(root, { recursive: true, force: true });
    }
});
