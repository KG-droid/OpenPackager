namespace OpenPackager.Assistant;

/// <summary>The models that the program knows. The addresses name a fixed version, so the file cannot change behind them.</summary>
public static class LanguageModels
{
    private const string Site = "https://huggingface.co/", Apache = "Apache 2.0";

    public static IReadOnlyList<LanguageModel> All { get; } =
    [
        new("granite", "Granite 4.2 3B (IBM)", "The smaller and quicker one.", Site + "ibm-granite/granite-4.2-3b-GGUF/resolve/c40945d71cd90f249a56985e8155551a9188dc30/granite-4.2-3b-Q4_K_M.gguf", 2_244_011_552, "e0406663965846ae22a403456eb826ccce5f450840491f71952f18a7cb78e7d5", 6, Apache),
        new("qwen", "Qwen3.5 4B (Alibaba)", "Larger. Try it when the other one misunderstands you.", Site + "ggml-org/Qwen3.5-4B-GGUF/resolve/8d43d974efc48399cb58957ad49c8b26bf5a109c/Qwen3.5-4B-Q4_K_M.gguf", 3_032_091_584, "217002fa8008ef4fc6d548353a3aebef055a96e6ff8e0e2c0953ef8254a89c14", 8, Apache)
    ];
}
