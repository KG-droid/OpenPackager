namespace OpenPackager.Assistant;

/// <summary>The models that the program knows. The addresses name a fixed version, so the file cannot change behind them.</summary>
public static class LanguageModels
{
    private const string Site = "https://huggingface.co/", Apache = "Apache 2.0";

    public static IReadOnlyList<LanguageModel> All { get; } =
    [
        new("granite", "Granite 4.2 3B (IBM)", "The smallest and quickest of the three.", Site + "ibm-granite/granite-4.2-3b-GGUF/resolve/c40945d71cd90f249a56985e8155551a9188dc30/granite-4.2-3b-Q4_K_M.gguf", 2_244_011_552, "e0406663965846ae22a403456eb826ccce5f450840491f71952f18a7cb78e7d5", 6, Apache),
        new("qwen", "Qwen3.5 4B (Alibaba)", "", Site + "ggml-org/Qwen3.5-4B-GGUF/resolve/8d43d974efc48399cb58957ad49c8b26bf5a109c/Qwen3.5-4B-Q4_K_M.gguf", 3_032_091_584, "217002fa8008ef4fc6d548353a3aebef055a96e6ff8e0e2c0953ef8254a89c14", 8, Apache),
        new("gemma", "Gemma 4 E2B (Google)", "", Site + "google/gemma-4-E2B-it-qat-q4_0-gguf/resolve/675cff42a74c774d6cb76f76d8eacb49b48c9b93/gemma-4-E2B_q4_0-it.gguf", 3_349_516_256, "fa401b55b07ee70a54c6dae3903c783a6e65064312529ea57175cb5f8dec6634", 8, Apache)
    ];
}
