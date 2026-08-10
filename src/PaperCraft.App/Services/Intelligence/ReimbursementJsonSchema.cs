namespace PaperCraft.App.Services.Intelligence;

public static class ReimbursementJsonSchema
{
    public static AiJsonSchema Create() =>
        new(
            "papercraft_reimbursement_entries",
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new Dictionary<string, object?>
                {
                    ["entries"] = new Dictionary<string, object?>
                    {
                        ["type"] = "array",
                        ["items"] = new Dictionary<string, object?>
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = false,
                            ["properties"] = new Dictionary<string, object?>
                            {
                                ["date"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "string",
                                    ["pattern"] = "^(?:[0-9]{6}|待确认)$",
                                },
                                ["summary"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "string",
                                    ["minLength"] = 1,
                                    ["maxLength"] = 40,
                                },
                                ["amount"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "number",
                                    ["exclusiveMinimum"] = 0,
                                },
                                ["source"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "string",
                                    ["pattern"] = "^(?:第 [1-9][0-9]* 页 · 槽位 [1-9][0-9]*|人工录入)$",
                                },
                                ["attachments"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "integer",
                                    ["minimum"] = 1,
                                    ["maximum"] = 99,
                                },
                                ["paymentTime"] = NullableString(),
                                ["merchant"] = NullableString(),
                                ["orderNumber"] = NullableString(),
                                ["invoiceNumber"] = NullableString(),
                            },
                            ["required"] = new[]
                            {
                                "date",
                                "summary",
                                "amount",
                                "source",
                                "attachments",
                                "paymentTime",
                                "merchant",
                                "orderNumber",
                                "invoiceNumber",
                            },
                        },
                    },
                },
                ["required"] = new[] { "entries" },
            });

    private static Dictionary<string, object?> NullableString() =>
        new()
        {
            ["type"] = new[] { "string", "null" },
        };
}
