import assert from "node:assert/strict";
import { execFile, spawn } from "node:child_process";
import { cp, mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { promisify } from "node:util";
import test from "node:test";

const executeFile = promisify(execFile);
const marketplaceName = "luna-discovery-test";

function isolatedEnvironment(profile, home) {
    const inheritedNames = new Set(["PATH", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT", "TEMP", "TMP"]);
    const environment = Object.fromEntries(Object.entries(process.env).filter(([name]) => inheritedNames.has(name.toUpperCase())));
    return { ...environment, CODEX_HOME: home, HOME: profile, USERPROFILE: profile, APPDATA: profile, LOCALAPPDATA: profile };
}

function connectAppServer(executable, profile, environment) {
    const process = spawn(executable, ["app-server", "--stdio"], { cwd: profile, env: environment, windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
    const output = createInterface({ input: process.stdout });
    const pending = new Map();
    let requestId = 0;
    process.stderr.resume();

    function rejectPending(error) {
        for (const request of pending.values()) {
            clearTimeout(request.timer);
            request.reject(error);
        }

        pending.clear();
    }

    process.on("error", rejectPending);
    process.on("exit", (code, signal) => rejectPending(new Error(`Discovery App Server exited (${code ?? signal}).`)));
    output.on("line", line => {
        let message;
        try {
            message = JSON.parse(line);
        } catch {
            return;
        }

        const request = pending.get(message.id);
        if (!request) {
            return;
        }

        clearTimeout(request.timer);
        pending.delete(message.id);
        if (message.error) {
            request.reject(new Error(`App Server rejected ${request.method}: ${JSON.stringify(message.error)}`));
        } else {
            request.resolve(message.result);
        }
    });

    return {
        notify(method) {
            process.stdin.write(JSON.stringify({ method }) + "\n");
        },
        request(method, params) {
            return new Promise((resolve, reject) => {
                const id = ++requestId;
                const timer = setTimeout(() => {
                    pending.delete(id);
                    reject(new Error(`App Server did not answer ${method}.`));
                }, 30_000);
                pending.set(id, { method, timer, resolve, reject });
                process.stdin.write(JSON.stringify({ id, method, params }) + "\n");
            });
        },
        async close() {
            rejectPending(new Error("Discovery check finished."));
            if (process.exitCode === null && process.signalCode === null) {
                process.stdin.end();
                await new Promise(resolve => {
                    const timer = setTimeout(resolve, 1_000);
                    process.once("exit", () => { clearTimeout(timer); resolve(); });
                });
            }

            if (process.exitCode === null && process.signalCode === null) {
                await executeFile("taskkill.exe", ["/PID", String(process.pid), "/T", "/F"], { windowsHide: true });
            }

            output.close();
        }
    };
}

test("running Desktop App Server discovers live plugin installation, update and removal", {
    skip: process.platform !== "win32" || !process.env.LUNA_TEST_CODEX_CLI || !process.env.LUNA_TEST_PACKAGE,
    timeout: 120_000
}, async () => {
    const executable = resolve(process.env.LUNA_TEST_CODEX_CLI);
    const packagePath = resolve(process.env.LUNA_TEST_PACKAGE);
    let manifestRelativePath = "plugin.json";
    let manifestText;
    try {
        manifestText = await readFile(join(packagePath, manifestRelativePath), "utf8");
    } catch (error) {
        if (error.code !== "ENOENT") {
            throw error;
        }

        manifestRelativePath = join(".codex-plugin", "plugin.json");
        manifestText = await readFile(join(packagePath, manifestRelativePath), "utf8");
    }

    const manifest = JSON.parse(manifestText);
    assert.equal(manifest.name, "custom-provider-limits");
    const fixtureVersions = ["0.0.1", "0.0.2"];
    const sourceMcp = JSON.parse(await readFile(join(packagePath, "mcp.json"), "utf8"));
    const root = await mkdtemp(join(tmpdir(), "luna-plugin-discovery-"));
    const profile = join(root, "profile");
    const home = join(root, "codex-home");
    const marketplace = join(root, "marketplace");
    let server;
    try {
        await Promise.all([mkdir(profile), mkdir(home), mkdir(join(marketplace, ".agents", "plugins"), { recursive: true })]);
        await writeFile(join(home, "config.toml"), "[features]\nplugins = true\n");
        for (const version of fixtureVersions) {
            const pluginPath = join(marketplace, "plugins", `${manifest.name}-${version}`);
            await cp(packagePath, pluginPath, { recursive: true });
            await writeFile(join(pluginPath, manifestRelativePath), JSON.stringify({ ...manifest, version }));
            const iconPath = join(pluginPath, "assets", "icon.svg");
            const icon = await readFile(iconPath, "utf8");
            assert.ok(icon.includes("</svg>"));
            await writeFile(iconPath, icon.replace("</svg>", `<!-- live-fixture-${version} --></svg>`));
            assert.deepEqual(JSON.parse(await readFile(join(pluginPath, "mcp.json"), "utf8")), sourceMcp);
        }

        const environment = isolatedEnvironment(profile, home);
        const options = { cwd: profile, env: environment, windowsHide: true, timeout: 40_000, maxBuffer: 256 * 1024 };
        server = connectAppServer(executable, profile, environment);
        await server.request("initialize", { clientInfo: { name: "luna_discovery_check", version: "1.0" }, capabilities: { experimentalApi: true } });
        server.notify("initialized");
        const beforeInstall = await server.request("mcpServerStatus/list", { detail: "toolsAndAuthOnly", limit: 100 });
        assert.deepEqual(beforeInstall.data, []);

        for (const version of fixtureVersions) {
            await writeFile(join(marketplace, ".agents", "plugins", "marketplace.json"), JSON.stringify({
                name: marketplaceName,
                plugins: [{ name: manifest.name, source: { source: "local", path: `./plugins/${manifest.name}-${version}` }, policy: { installation: "AVAILABLE", authentication: "ON_INSTALL" }, category: "Productivity" }]
            }));
            if (version === fixtureVersions[0]) {
                await executeFile(executable, ["plugin", "marketplace", "add", marketplace, "--json"], options);
            }

            const { stdout } = await executeFile(executable, ["plugin", "add", `${manifest.name}@${marketplaceName}`, "--json"], options);
            assert.equal(JSON.parse(stdout).version, version);
            const catalog = await server.request("mcpServerStatus/list", { detail: "toolsAndAuthOnly", limit: 100 });
            const discovered = catalog.data.find(item => item.pluginId === `${manifest.name}@${marketplaceName}` && item.name === "custom-provider-limits");
            assert.ok(discovered, "The running App Server must discover the externally installed plugin.");
            assert.equal(discovered.toolsError, null, discovered.toolsError);
            const tools = Object.values(discovered.tools);
            const launch = tools.find(tool => tool.name === "custom_provider_limits");
            assert.ok(launch, "The real plugin loader must discover the launch tool.");
            assert.equal(launch.annotations.readOnlyHint, true);
            assert.equal(launch._meta.ui.resourceUri, "ui://custom-provider-limits/dashboard");
            assert.deepEqual(launch._meta["openai/ui"].entrypoints, [{ type: "global" }, { type: "thread" }]);
            assert.deepEqual(tools.find(tool => tool.name === "custom_provider_usage")?._meta.ui.visibility, ["app"]);
            const icon = launch.icons?.find(item => item.src.startsWith("data:image/svg+xml;base64,"));
            assert.ok(icon, "The current worker must publish its initialized icon.");
            const iconMarkup = Buffer.from(icon.src.split(",")[1], "base64").toString("utf8");
            assert.ok(iconMarkup.includes(`<!-- live-fixture-${version} -->`), "A package update must start the new worker in the existing App Server.");
        }

        await executeFile(executable, ["plugin", "remove", `${manifest.name}@${marketplaceName}`, "--json"], options);
        const afterRemoval = await server.request("mcpServerStatus/list", { detail: "toolsAndAuthOnly", limit: 100 });
        assert.deepEqual(afterRemoval.data, []);
        const listed = await executeFile(executable, ["plugin", "list", "--json"], options);
        assert.deepEqual(JSON.parse(listed.stdout).installed, []);
        for (const version of fixtureVersions) {
            const retainedManifest = await readFile(join(marketplace, "plugins", `${manifest.name}-${version}`, manifestRelativePath), "utf8");
            assert.equal(JSON.parse(retainedManifest).version, version);
        }
    } finally {
        try {
            await server?.close();
        } finally {
            assert.ok(root.startsWith(join(tmpdir(), "luna-plugin-discovery-")));
            await rm(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
        }
    }
});
