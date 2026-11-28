import assert from "node:assert/strict";
import { createServer } from "node:http";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { readUsage } from "./mcp-client.mjs";

test("isolated quota profile leaves the active home and inherited environment unchanged", { skip: !process.env.LUNA_TEST_PACKAGE }, async () => {
    const root = await mkdtemp(join(tmpdir(), "luna-profile-routing-"));
    const normalHome = join(root, "active-codex");
    const isolatedHome = join(root, "OpencodeEtProxy", "LunaLimits", "codex-home");
    let expectedKey = "synthetic-inherited";
    const provider = createServer((request, response) => {
        assert.equal(request.url, "/v1/usage");
        assert.equal(request.headers.authorization, "Bearer " + expectedKey);
        response.writeHead(200, { "content-type": "application/json" });
        response.end(JSON.stringify({ limits: [] }));
    });
    await new Promise(resolve => provider.listen(0, "127.0.0.1", resolve));
    const baseUrl = `http://127.0.0.1:${provider.address().port}`;
    const environment = { ...process.env, CODEX_HOME: normalHome, CODEXLB_API_KEY: expectedKey, LOCALAPPDATA: root, LUNA_BASE_URL: baseUrl, TEMP: root, TMP: root };
    delete environment.LUNA_CODEX_HOME;
    const command = join(process.env.LUNA_TEST_PACKAGE, "bin", process.platform === "win32" ? "OpencodeEtProxy.exe" : "OpencodeEtProxy");
    try {
        await mkdir(normalHome);
        const normalConfig = `model_provider = "current-chat"\n[model_providers.codex-lb]\nbase_url = "${baseUrl}/v1"\n`;
        await writeFile(join(normalHome, "config.toml"), normalConfig);
        await writeFile(join(normalHome, ".env"), 'CODEXLB_API_KEY="synthetic-normal"\n');
        assert.equal((await readUsage({ command, environment })).status, "ok");

        await mkdir(isolatedHome, { recursive: true });
        await writeFile(join(isolatedHome, "config.toml"), `[model_providers.codex-lb]\nbase_url = "${baseUrl}/v1"\n`);
        assert.equal((await readUsage({ command, environment })).status, "ok");
        await writeFile(join(isolatedHome, ".env"), 'CODEXLB_API_KEY="synthetic-private"\n');
        expectedKey = "synthetic-private";
        environment.codexlb_api_key = "synthetic-lowercase-inherited";
        assert.equal((await readUsage({ command, environment })).status, "ok");
        assert.equal(environment.CODEXLB_API_KEY, "synthetic-inherited");
        assert.equal(environment.codexlb_api_key, "synthetic-lowercase-inherited");
        delete environment.codexlb_api_key;

        await writeFile(join(isolatedHome, "config.toml"), `# Managed by Luna Limits.\r\n[model_providers.codex-lb]\r\nbase_url = "${baseUrl}"\r\n`);
        const savedServerEnvironment = { ...environment };
        delete savedServerEnvironment.LUNA_BASE_URL;
        assert.equal((await readUsage({ command, environment: savedServerEnvironment })).status, "ok");

        expectedKey = "synthetic-inherited";
        assert.equal((await readUsage({ command, environment: { ...environment, LUNA_CODEX_HOME: normalHome } })).status, "ok");
        const noOverride = { ...environment, LUNA_CODEX_HOME: normalHome };
        delete noOverride.CODEXLB_API_KEY;
        expectedKey = "synthetic-normal";
        assert.equal((await readUsage({ command, environment: noOverride })).status, "ok");

        await writeFile(join(isolatedHome, "config.toml"), '[model_providers.codex-lb]\nbase_url = "https://other.example.test/v1"\n');
        assert.equal((await readUsage({ command, environment })).status, "unavailable");
        assert.equal(await readFile(join(normalHome, "config.toml"), "utf8"), normalConfig);
        assert.equal(await readFile(join(normalHome, ".env"), "utf8"), 'CODEXLB_API_KEY="synthetic-normal"\n');
    } finally {
        await new Promise(resolve => provider.close(resolve));
        assert.ok(root.startsWith(join(tmpdir(), "luna-profile-routing-")));
        await rm(root, { recursive: true, force: true });
    }
});
