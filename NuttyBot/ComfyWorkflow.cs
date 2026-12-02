using System.Text.Json.Nodes;

namespace NuttyBot;

internal static class ComfyWorkflow
{
    internal const string Diffusion = "qwen_image_2.1_turbo_int8_convrot.safetensors";
    internal const string Encoder = "qwen3vl_8b_int8_convrot.safetensors";
    internal const string Vae = "qwen_image_2.1_vae_bf16.safetensors";
    internal static readonly string[] ModelPaths =
        [Path.Combine("diffusion_models", Diffusion), Path.Combine("text_encoders", Encoder), Path.Combine("vae", Vae)];

    // Native ComfyUI nodes and the official Turbo eight-step sampling schedule.
    // No prompt enhancer, custom nodes, network tools, or user-supplied graphs.
    public static JsonObject Build(string subject, ImageGenerationSettings settings, long seed) => new()
    {
        ["1"] = Node("UNETLoader", new() { ["unet_name"] = Diffusion, ["weight_dtype"] = "default" }),
        ["2"] = Node("CLIPLoader", new() { ["clip_name"] = Encoder, ["type"] = "qwen_image", ["device"] = "cpu" }),
        ["3"] = Node("VAELoader", new() { ["vae_name"] = Vae }),
        ["4"] = Node("TextEncodeQwenImage21", new()
        {
            ["clip"] = Link("2"), ["prompt"] = subject, ["negative_prompt"] = "", ["resolution"] = 1024
        }),
        ["5"] = Node("EmptyLatentImage", new()
        {
            ["width"] = settings.Width, ["height"] = settings.Height, ["batch_size"] = 1
        }),
        ["6"] = Node("RandomNoise", new() { ["noise_seed"] = seed }),
        ["7"] = Node("CFGGuider", new()
        {
            ["model"] = Link("1"), ["positive"] = Link("4"), ["negative"] = Link("4", 1), ["cfg"] = 1.0
        }),
        ["8"] = Node("KSamplerSelect", new() { ["sampler_name"] = "euler" }),
        ["9"] = Node("ManualSigmas", new()
        {
            ["sigmas"] = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0"
        }),
        ["10"] = Node("SamplerCustomAdvanced", new()
        {
            ["noise"] = Link("6"), ["guider"] = Link("7"), ["sampler"] = Link("8"),
            ["sigmas"] = Link("9"), ["latent_image"] = Link("5")
        }),
        ["11"] = Node("VAEDecode", new() { ["samples"] = Link("10"), ["vae"] = Link("3") }),
        ["12"] = Node("PreviewImage", new() { ["images"] = Link("11") })
    };

    private static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
    private static JsonArray Link(string id, int output = 0) => new(JsonValue.Create(id), JsonValue.Create(output));
}
