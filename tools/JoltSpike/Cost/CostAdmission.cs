using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed record CostRunner(string Run, string Attempt, string Job, string Name)
{
    internal static CostRunner Hosted() => new(CostAdmission.EnvironmentValue("GITHUB_RUN_ID"),
        CostAdmission.EnvironmentValue("GITHUB_RUN_ATTEMPT"), CostAdmission.EnvironmentValue("GITHUB_JOB"),
        CostAdmission.EnvironmentValue("RUNNER_NAME"));
}

internal sealed record CostRequest(string Sha, string Workload, string Rid, string Determinism, string Count,
    string FixtureHash, string AuditHash, string ArtifactHash, CostRunner Runner, string Pass = "scoring");

internal sealed record CostCampaign(string Sha, string Ref, string Workload, string Host, string Determinism,
    int Samples, int Window, long Run, int Attempt,
    [property: JsonPropertyName("recipe_sha256")] string RecipeSha256)
{
    internal static string Branch(CostRequest request, int window) => FormattableString.Invariant(
        $"refs/heads/m3-campaign/{request.Workload}/{request.Rid}/{request.Determinism}/{request.Count}/w{window}");
}

internal sealed record CostBuildAudit(string Sha, string Rid, string ArtifactHash, string CompileCommandsHash,
    string Determinism, string InstructionSet, string FloatingPoint, CostRunner Runner, bool Instrumented = false)
{
    internal const uint Deterministic = 1, FpPrecise = 2, Sse2 = 4, Neon = 8, Release = 16, Probes = 32;

    internal uint ExpectedFlags() =>
        (Determinism == "on" ? Deterministic : 0) | FpPrecise | Release |
        (InstructionSet == "NEON" ? Neon : Sse2) | (Instrumented ? Probes : 0);
}

internal sealed record CostApproval(CostRequest Request, CostBuildAudit Build, int Samples);

internal static class CostAdmission
{
    internal static unsafe CostApproval Read(CostRequest request, string auditPath, string artifactPath)
    {
        string workspace = EnvironmentValue("GITHUB_WORKSPACE");
        string detachedHead = File.ReadAllText(Path.Combine(workspace, ".git", "HEAD")).Trim();
        using var push = JsonDocument.Parse(File.ReadAllBytes(EnvironmentValue("GITHUB_EVENT_PATH")));
        CostCampaign campaign = JsonSerializer.Deserialize<CostCampaign>(EnvironmentValue("M3_CAMPAIGN"), CostFixtures.Json)
            ?? throw new InvalidDataException("The campaign admission record is empty.");
        byte[] bytes = File.ReadAllBytes(auditPath);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != request.AuditHash ||
            push.RootElement.GetProperty("deleted").ValueKind != JsonValueKind.False ||
            push.RootElement.GetProperty("after").GetString() != campaign.Sha ||
            push.RootElement.GetProperty("ref").GetString() != campaign.Ref ||
            EnvironmentValue("GITHUB_REF") != campaign.Ref || EnvironmentValue("GITHUB_SHA") != campaign.Sha)
            throw new InvalidOperationException("The hosted push must match the admitted source, branch and audit.");
        var audit = JsonSerializer.Deserialize<CostBuildAudit>(bytes, CostFixtures.Json)
            ?? throw new InvalidDataException("The build audit is empty.");
        if (audit.Instrumented != JoltCostScope.ProbesAvailable)
            throw new InvalidOperationException("The managed adapter probe mode differs from the audited native build.");
        if (request.Workload == "cloth" && (audit.Instrumented != ClothPhaseProbes.Available ||
            audit.Instrumented != ClothCostInstrumentation.ProbesAvailable))
            throw new InvalidOperationException("The managed cloth probe modes differ from the audited native build.");
        string actualArtifactHash = HashFile(artifactPath);
        uint binaryFlags = KhaozNative.khaoz_physics_cost_flags();
        Span<byte> source = stackalloc byte[40];
        fixed (byte* destination = source)
            if (KhaozNative.khaoz_physics_cost_source(destination, (uint)source.Length) != source.Length)
                throw new InvalidOperationException("The loaded cost artifact has no compiled checkout identity.");
        string binarySha = Encoding.ASCII.GetString(source);
        Span<byte> database = stackalloc byte[64];
        fixed (byte* destination = database)
            if (KhaozNative.khaoz_physics_cost_database(destination, (uint)database.Length) != database.Length)
                throw new InvalidOperationException("The loaded cost artifact lacks a compilation database digest.");
        string binaryDatabase = Encoding.ASCII.GetString(database);
        return Validate(request, audit, binaryFlags, binarySha, binaryDatabase, actualArtifactHash, detachedHead, campaign);
    }

    internal static CostApproval Validate(CostRequest request, CostBuildAudit audit, uint binaryFlags,
        string binarySha, string binaryDatabase, string artifactHash, string detachedHead, CostCampaign campaign)
    {
        if (request.Sha != detachedHead || request.Sha != binarySha || audit.Sha != request.Sha || audit.Rid != request.Rid ||
            audit.ArtifactHash != artifactHash || artifactHash != request.ArtifactHash || audit.Runner != request.Runner ||
            audit.CompileCommandsHash != binaryDatabase || request.Pass is not ("scoring" or "attribution") ||
            audit.Instrumented != (request.Pass == "attribution") ||
            audit.Determinism != request.Determinism || request.Determinism is not ("on" or "off") ||
            audit.InstructionSet != (request.Rid == "osx-arm64" ? "NEON" : "SSE2") ||
            audit.FloatingPoint != "precise/no-contraction" || !IsDigest(audit.CompileCommandsHash, 64) ||
            !IsDigest(request.Sha, 40) || !IsDigest(request.ArtifactHash, 64) || !IsDigest(request.FixtureHash, 64) ||
            !IsDigest(request.AuditHash, 64) || binaryFlags != audit.ExpectedFlags() ||
            !int.TryParse(request.Count, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > 600 || count.ToString(CultureInfo.InvariantCulture) != request.Count ||
            campaign.Sha != request.Sha || campaign.Workload != request.Workload ||
            campaign.Host != request.Rid || campaign.Determinism != request.Determinism ||
            campaign.Samples != count || campaign.RecipeSha256 != request.FixtureHash ||
            campaign.Window is < 1 or > 999 || campaign.Ref != CostCampaign.Branch(request, campaign.Window) ||
            campaign.Run.ToString(CultureInfo.InvariantCulture) != request.Runner.Run ||
            campaign.Attempt.ToString(CultureInfo.InvariantCulture) != request.Runner.Attempt ||
            request.Workload is not ("physics" or "cloth") ||
            (request.Workload == "cloth" && (count < 3 || request.Determinism != "on")))
            throw new InvalidOperationException("The campaign, audited build, binary flags or runner identity differ.");
        return new(request, audit, count);
    }

    private static bool IsDigest(string input, int length) =>
        input is not null && input.Length == length && input.All(char.IsAsciiHexDigitLower);

    internal static string EnvironmentValue(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Missing {name}.");

    internal static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
