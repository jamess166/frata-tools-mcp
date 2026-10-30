import { callRevit } from "../bridge.js";

export const asText = (value: unknown) => ({
  content: [{ type: "text" as const, text: JSON.stringify(value, null, 2) }],
});

/** Runs a bridge command and turns failures into MCP tool errors instead of protocol errors. */
export async function run(command: string, args: object = {}) {
  try {
    return asText(await callRevit(command, args));
  } catch (e) {
    return {
      isError: true,
      content: [{ type: "text" as const, text: e instanceof Error ? e.message : String(e) }],
    };
  }
}
