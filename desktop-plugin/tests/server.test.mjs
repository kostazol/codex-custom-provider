import assert from "node:assert/strict";
import { createServer as createHttpServer } from "node:http";
import { mkdtemp, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { connectNativeClient } from "./mcp-client.mjs";

test("display names and release metadata use the custom-provider identity", async () => {
    const loadJson = async name => JSON.parse(await readFile(new URL("../" + name, import.meta.url), "utf8"));
    const manifest = await loadJson("plugin.json");
    const marketplace = await loadJson("marketplace.json");
    const packageInfo = await loadJson("package.json");
    const packageLock = await loadJson("package-lock.json");
    const mcp = await loadJson("mcp.json");
    assert.equal(manifest.name, "custom-provider-limits");
    assert.equal(marketplace.name, "custom-provider-local");
    assert.equal(manifest.extensions["com.openai"].interface.displayName, "Custom Provider Limits");
    assert.equal(marketplace.interface.displayName, "Custom Provider");
    assert.equal(manifest.version, "0.4.5");
    assert.equal(packageInfo.version, manifest.version);
    assert.equal(packageLock.version, manifest.version);
    assert.equal(packageLock.packages[""].version, manifest.version);
    assert.equal(packageInfo.dependencies, undefined);
    assert.equal(packageInfo.devDependencies["@modelcontextprotocol/sdk"], "1.32.2");
    assert.equal(mcp.mcpServers["custom-provider-limits"].command, "OpencodeEtProxy.exe");
    assert.deepEqual(mcp.mcpServers["custom-provider-limits"].args, ["mcp-server"]);
});

test("packaged stdio server reads the real usage executable against an isolated provider", { skip: !process.env.LUNA_TEST_PACKAGE }, async () => {
    const home = await mkdtemp(join(tmpdir(), "custom-provider-limits-check-"));
    let calls = 0;
    let fail = false;
    const provider = createHttpServer((request, response) => {
        assert.equal(request.method, "GET");
        assert.equal(request.url, "/v1/usage");
        assert.equal(request.headers.authorization, "Bearer synthetic-luna-key");
        calls++;
        response.writeHead(fail ? 503 : 200, { "content-type": "application/json" });
        response.end(fail ? "synthetic-private-error" : JSON.stringify({ limits: [{ source: "api_key_limit", limit_type: "total_tokens", limit_window: "week", max_value: 100, remaining_value: 0 }], account_pool_usage: { primary: 0 } }));
    });
    await new Promise(resolve => provider.listen(0, "127.0.0.1", resolve));
    const client = await connectNativeClient({ environment: {
        ...process.env,
        CODEXLB_API_KEY: "synthetic-luna-key",
        CODEX_HOME: home,
        LUNA_CODEX_HOME: home,
        LUNA_BASE_URL: "http://127.0.0.1:" + provider.address().port,
        APPDATA: home,
        LOCALAPPDATA: home,
        TEMP: home,
        TMP: home
    } });
    try {
        const { tools } = await client.listTools();
        const launch = tools.find(tool => tool.name === "custom_provider_limits");
        assert.equal(launch.title, "Custom Provider Limits");
        assert.deepEqual(launch._meta["openai/ui"].entrypoints, [{ type: "global" }, { type: "thread" }]);
        assert.equal(launch._meta.ui.resourceUri, "ui://custom-provider-limits/dashboard");
        assert.equal(launch.annotations.readOnlyHint, true);
        const { contents } = await client.readResource({ uri: "ui://custom-provider-limits/dashboard" });
        assert.equal(contents[0].mimeType, "text/html;profile=mcp-app");
        assert.match(contents[0].text, /ui\/initialize/);
        assert.match(contents[0].text, /Custom Provider Limits/);
        assert.doesNotMatch(contents[0].text, /CUSTOM_PROVIDER_LIMITS_APP_SCRIPT|CODEXLB_API_KEY|pool|Пул аккаунтов/);
        await assert.rejects(client.callTool({ name: "custom_provider_limits", arguments: { key: "synthetic" } }));
        await assert.rejects(client.readResource({ uri: "file:///unrelated" }));
        const result = await client.callTool({ name: "custom_provider_limits", arguments: {} });
        assert.equal(result.structuredContent.status, "ok");
        assert.equal(result.structuredContent.limits[0].remainingPercent, 0);
        assert.deepEqual(Object.keys(result.structuredContent).sort(), ["fetchedAt", "limits", "status"]);
        assert.doesNotMatch(JSON.stringify(result), /pool|primary|secondary/);
        const refreshed = await client.callTool({ name: "custom_provider_usage", arguments: {} });
        assert.equal(refreshed.structuredContent.limits[0].remainingPercent, 0);
        assert.doesNotMatch(JSON.stringify(refreshed), /pool|primary|secondary/);
        assert.equal(calls, 2);
        fail = true;
        const error = await client.callTool({ name: "custom_provider_usage", arguments: {} });
        assert.equal(error.isError, true);
        assert.equal(error.structuredContent.status, "unavailable");
        assert.doesNotMatch(JSON.stringify(error), /synthetic-private-error|synthetic-luna-key/);
        assert.equal(calls, 3);
        const unavailablePage = await client.callTool({ name: "custom_provider_limits", arguments: {} });
        assert.equal(unavailablePage.isError, false);
        assert.equal(unavailablePage.structuredContent.status, "unavailable");
        assert.equal(calls, 4);
    } finally {
        await client.close();
        await new Promise(resolve => provider.close(resolve));
        await rm(home, { recursive: true, force: true });
    }
});
