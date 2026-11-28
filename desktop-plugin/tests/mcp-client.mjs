import { dirname, join, resolve } from "node:path";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

export async function connectNativeClient({ command, environment = process.env, pluginRoot = process.env.LUNA_TEST_PACKAGE } = {}) {
    const root = pluginRoot || dirname(dirname(command));
    const client = new Client({ name: "luna-native-interop-check", version: "1.0" });
    const transport = new StdioClientTransport({
        command: command || join(resolve(root), "bin", process.platform === "win32" ? "OpencodeEtProxy.exe" : "OpencodeEtProxy"),
        args: ["mcp-server"],
        cwd: root,
        env: environment,
        stderr: "pipe"
    });
    try {
        await client.connect(transport);
        return client;
    } catch (error) {
        await client.close();
        throw error;
    }
}

export async function readUsage(options) {
    const client = await connectNativeClient(options);
    try {
        return (await client.callTool({ name: "custom_provider_usage", arguments: {} })).structuredContent;
    } finally {
        await client.close();
    }
}
