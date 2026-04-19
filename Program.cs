using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Amazon;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;

/// <summary>
/// Creates a Lambda function in Paris (eu-west-3) with an environment variable
/// ENVIRONMENT_NAME=dev, and a Python handler that returns it.
///
/// Prerequisites (NuGet):
///   AWSSDK.Lambda
///   AWSSDK.IdentityManagement
/// </summary>
class Program
{
    // ── Configuration ────────────────────────────────────────────────────────
    private const string Region        = "eu-west-3";           // Paris
    private const string LambdaName    = "env-var-printer";
    private const string RoleName      = "lambda-env-printer-role";
    private const string LambdaRuntime = "python3.12";
    private const string LambdaHandler = "handler.lambda_handler";

    // ── Environment variables that will be injected into the Lambda ──────────
    private static readonly Dictionary<string, string> EnvVars = new()
    {
        { "ENVIRONMENT_NAME", "dev" }       // ← change the value here if needed
    };

    // ── Python handler ───────────────────────────────────────────────────────
    private const string PythonCode = @"
import json
import os

def lambda_handler(event, context):
    env_name = os.getenv('ENVIRONMENT_NAME')
    print(f'ENVIRONMENT_NAME = {env_name}')
    return env_name
";

    // ── IAM trust policy ─────────────────────────────────────────────────────
    private const string TrustPolicy = @"{
  ""Version"": ""2012-10-17"",
  ""Statement"": [{
    ""Effect"": ""Allow"",
    ""Principal"": { ""Service"": ""lambda.amazonaws.com"" },
    ""Action"": ""sts:AssumeRole""
  }]
}";

    private const string LambdaBasicPolicy =
        "arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole";

    // ────────────────────────────────────────────────────────────────────────
    static async Task Main()
    {
        var endpoint = RegionEndpoint.GetBySystemName(Region);

        using var iamClient    = new AmazonIdentityManagementServiceClient();  // IAM is global
        using var lambdaClient = new AmazonLambdaClient(endpoint);

        Console.WriteLine("=== Lambda + Environment Variable Setup — Paris (eu-west-3) ===\n");

        // 1. IAM role ─────────────────────────────────────────────────────────
        string roleArn = await CreateOrGetIamRoleAsync(iamClient);
        Console.WriteLine($"Role ARN : {roleArn}\n");

        Console.WriteLine("Waiting 15 s for IAM role to propagate...");
        await Task.Delay(TimeSpan.FromSeconds(15));

        // 2. Lambda function with env vars ────────────────────────────────────
        string lambdaArn = await CreateOrUpdateLambdaAsync(lambdaClient, roleArn);
        Console.WriteLine($"Lambda ARN : {lambdaArn}\n");

        Console.WriteLine("\n✅  Done!");
        Console.WriteLine($"   Function  : {LambdaName}");
        Console.WriteLine($"   Env var   : ENVIRONMENT_NAME = {EnvVars["ENVIRONMENT_NAME"]}");
        Console.WriteLine("\n   Test it in the AWS console → Lambda → Test,");
        Console.WriteLine("   or run:  aws lambda invoke --function-name env-var-printer out.json && cat out.json");
    }

    // ── Step 1 : IAM role ────────────────────────────────────────────────────
    static async Task<string> CreateOrGetIamRoleAsync(AmazonIdentityManagementServiceClient iam)
    {
        Console.WriteLine($"[1/2] Creating IAM role '{RoleName}'...");
        try
        {
            var resp = await iam.CreateRoleAsync(new CreateRoleRequest
            {
                RoleName                 = RoleName,
                AssumeRolePolicyDocument = TrustPolicy,
                Description              = "Execution role for env-var-printer Lambda"
            });

            await iam.AttachRolePolicyAsync(new AttachRolePolicyRequest
            {
                RoleName  = RoleName,
                PolicyArn = LambdaBasicPolicy
            });

            Console.WriteLine("  Role created.");
            return resp.Role.Arn;
        }
        catch (EntityAlreadyExistsException)
        {
            Console.WriteLine("  Role already exists — reusing it.");
            var resp = await iam.GetRoleAsync(new GetRoleRequest { RoleName = RoleName });
            return resp.Role.Arn;
        }
    }

    // ── Step 2 : Lambda with environment variables ───────────────────────────
    static async Task<string> CreateOrUpdateLambdaAsync(AmazonLambdaClient lambda, string roleArn)
    {
        Console.WriteLine($"[2/2] Deploying Lambda function '{LambdaName}'...");
        byte[] zipBytes = BuildZipPackage();

        var environment = new Amazon.Lambda.Model.Environment
        {
            Variables = EnvVars
        };

        try
        {
            var resp = await lambda.CreateFunctionAsync(new CreateFunctionRequest
            {
                FunctionName = LambdaName,
                Runtime      = LambdaRuntime,
                Role         = roleArn,
                Handler      = LambdaHandler,
                Code         = new FunctionCode { ZipFile = new MemoryStream(zipBytes) },
                Description  = "Prints the ENVIRONMENT_NAME env variable",
                Timeout      = 30,
                Environment  = environment       // ← env vars injected here
            });

            Console.WriteLine("  Lambda created.");
            Console.WriteLine($"  Environment variables set: {string.Join(", ", EnvVars)}");
            return resp.FunctionArn;
        }
        catch (ResourceConflictException)
        {
            Console.WriteLine("  Lambda already exists — updating code + env vars.");

            // Update code
            await lambda.UpdateFunctionCodeAsync(new UpdateFunctionCodeRequest
            {
                FunctionName = LambdaName,
                ZipFile      = new MemoryStream(zipBytes)
            });

            // Update env vars separately
            var resp = await lambda.UpdateFunctionConfigurationAsync(new UpdateFunctionConfigurationRequest
            {
                FunctionName = LambdaName,
                Environment  = environment
            });

            Console.WriteLine($"  Environment variables updated: {string.Join(", ", EnvVars)}");
            return resp.FunctionArn;
        }
    }

    // ── Helper : build an in-memory ZIP with handler.py ──────────────────────
    static byte[] BuildZipPackage()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("handler.py", CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(PythonCode);
        }
        return ms.ToArray();
    }
}
