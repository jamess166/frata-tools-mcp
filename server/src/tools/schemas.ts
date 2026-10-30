import { z } from "zod";

export const parameterRef = z
  .object({
    builtIn: z.string().optional().describe("BuiltInParameter name, language independent, e.g. ALL_MODEL_TYPE_NAME"),
    name: z.string().optional().describe("Parameter display name (project/shared parameters)"),
  })
  .describe("Set builtIn OR name");

/** One comparison on one parameter; mirrors FrataLibrary's RuleCondition. */
export const condition = z.object({
  parameter: parameterRef,
  operator: z.enum([
    "Equals", "NotEquals", "Contains", "NotContains", "BeginsWith", "EndsWith",
    "Greater", "GreaterOrEqual", "Less", "LessOrEqual", "HasValue", "HasNoValue",
  ]),
  value: z.string().optional().describe("Not needed for HasValue / HasNoValue. Numeric values use Revit internal units (feet)."),
});
