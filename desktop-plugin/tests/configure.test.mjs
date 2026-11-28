import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import test from "node:test";

const executeFile = promisify(execFile);
const setupPath = fileURLToPath(new URL("../configure.ps1", import.meta.url));
const literal = value => "'" + value.replaceAll("'", "''") + "'";

test("Windows setup writes a private escaped profile and replaces its own key", { skip: process.platform !== "win32" }, async () => {
    const home = await mkdtemp(join(tmpdir(), "luna-private-setup-"));
    const key = 'synthetic-\\-"-$-key';
    try {
        const { stdout } = await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `. ${literal(setupPath)}; Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://example.test/v1' -ApiKey ${literal(key)}; [IO.Directory]::GetAccessControl(${literal(home)}).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value }`], { windowsHide: true });
        assert.equal(await readFile(join(home, ".env"), "utf8"), '# Managed by Custom Provider Limits.\r\nCODEXLB_API_KEY="synthetic-\\\\-\\"-\\$-key"\r\n');
        const config = await readFile(join(home, "config.toml"), "utf8");
        assert.match(config, /\[model_providers.codex-lb\]/);
        assert.doesNotMatch(config, /model_provider\s*=/);
        const identities = stdout.trim().split(/\r?\n/);
        assert.equal(identities.length, 2);
        assert.ok(identities.includes("S-1-5-18"));
        const envPath = literal(join(home, ".env"));
        const { stdout: fileAccess } = await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `. ${literal(setupPath)}; $acl=[IO.File]::GetAccessControl(${envPath}); $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-1-0'),'Read','Allow')); [IO.File]::SetAccessControl(${envPath},$acl); Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://example.test/v1' -ApiKey 'synthetic-replacement'; [IO.File]::GetAccessControl(${envPath}).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value }`], { windowsHide: true });
        assert.equal(new Set(fileAccess.trim().split(/\r?\n/)).size, 2, fileAccess);
        assert.doesNotMatch(fileAccess, /S-1-1-0/);
        assert.equal(await readFile(join(home, "config.toml"), "utf8"), config);
        assert.match(await readFile(join(home, ".env"), "utf8"), /synthetic-replacement/);
    } finally {
        assert.ok(home.startsWith(join(tmpdir(), "luna-private-setup-")));
        await rm(home, { recursive: true, force: true });
    }
});

test("Windows setup preserves unrelated profile files and rejects invalid keys", { skip: process.platform !== "win32" }, async () => {
    const home = await mkdtemp(join(tmpdir(), "luna-private-setup-"));
    try {
        await writeFile(join(home, "config.toml"), 'model_provider = "existing"\r\n');
        const command = `. ${literal(setupPath)}; $ErrorActionPreference='Stop'; Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://example.test/v1' -ApiKey 'synthetic-key'`;
        await assert.rejects(executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command], { windowsHide: true }));
        assert.equal(await readFile(join(home, "config.toml"), "utf8"), 'model_provider = "existing"\r\n');
        await assert.rejects(executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `. ${literal(setupPath)}; Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://example.test/v1' -ApiKey 'invalid key'`], { windowsHide: true }));
    } finally {
        assert.ok(home.startsWith(join(tmpdir(), "luna-private-setup-")));
        await rm(home, { recursive: true, force: true });
    }
});

test("owned server migration preserves the saved key and rejects missing credentials", { skip: process.platform !== "win32" }, async () => {
    const home = await mkdtemp(join(tmpdir(), "luna-private-setup-"));
    try {
        const migrate = `. ${literal(setupPath)}; Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://provider.example'`;
        await assert.rejects(executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", migrate], { windowsHide: true }));
        await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `. ${literal(setupPath)}; Save-CustomProviderProfile -HomePath ${literal(home)} -BaseUrl 'https://previous.example.test' -ApiKey 'synthetic-existing-key'`], { windowsHide: true });
        const keyBefore = await readFile(join(home, ".env"));
        const accessCommand = `[IO.File]::GetAccessControl(${literal(join(home, ".env"))}).GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access)`;
        const accessBefore = await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", accessCommand], { windowsHide: true });
        await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", migrate], { windowsHide: true });
        assert.deepEqual(await readFile(join(home, ".env")), keyBefore);
        assert.match(await readFile(join(home, "config.toml"), "utf8"), /base_url = "https:\/\/provider\.example"/);
        const accessAfter = await executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", accessCommand], { windowsHide: true });
        assert.equal(accessAfter.stdout, accessBefore.stdout);
        const modifiedConfig = await readFile(join(home, "config.toml"), "utf8") + 'model = "keep"\r\n';
        await writeFile(join(home, "config.toml"), modifiedConfig);
        await assert.rejects(executeFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", migrate], { windowsHide: true }));
        assert.equal(await readFile(join(home, "config.toml"), "utf8"), modifiedConfig);
        assert.deepEqual(await readFile(join(home, ".env")), keyBefore);
    } finally {
        assert.ok(home.startsWith(join(tmpdir(), "luna-private-setup-")));
        await rm(home, { recursive: true, force: true });
    }
});
