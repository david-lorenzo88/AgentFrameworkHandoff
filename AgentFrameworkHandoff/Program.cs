using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.DevUI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.ComponentModel;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Set up the Azure OpenAI client
var endpoint = builder.Configuration["AZURE_OPENAI_ENDPOINT"] ?? throw new InvalidOperationException("AZURE_OPENAI_ENDPOINT is not set.");
var deploymentName = builder.Configuration["AZURE_OPENAI_DEPLOYMENT_NAME"] ?? "gpt-4o-mini";

var chatClient = new AzureOpenAIClient(new Uri(endpoint), new AzureCliCredential())
            .GetChatClient(deploymentName)
            .AsIChatClient();

// Create the agent instances we'll use in the sequential workflow
// (these return ChatClientAgent-like objects provided by the chat client)
var intentAgent = chatClient.CreateAIAgent(name: "IntentAgent", instructions: "Determine what type of question was asked. Never answer yourself");
var moviesAgent = chatClient.CreateAIAgent(name: "MoviesAgent", instructions: "Your are an agent expert in movies, always respond directly with the best answer you have, do not ask further questions.");
var musicAgent = chatClient.CreateAIAgent(name: "MusicAgent", instructions: "Your are an agent expert in music, always respond directly with the best answer you have, do not ask further questions.");
var mathAgent = chatClient.CreateAIAgent(name: "MathAgent", instructions: "Your are an agent expert in maths, use tools to answer the question.", tools: [AIFunctionFactory.Create(Add)]);


// TODO: añadir agente con conexion a internet, añadir agente con tool calling (CALCULADORA)




while (true)
{
    List<ChatMessage> messages = [];
    Workflow workflow = AgentWorkflowBuilder.CreateHandoffBuilderWith(intentAgent)
        .WithHandoffs(intentAgent, [moviesAgent, musicAgent, mathAgent])
        .Build();

    Console.Write("> ");
    messages.Add(new(ChatRole.User, Console.ReadLine()!));
    messages.AddRange(await RunWorkflowAsync(workflow, messages));
}

///////////// TOOLS /////////////

[Description("Add two numbers and get the result")]
static string Add([Description("The first number")] decimal num1, [Description("The second number")] decimal num2)
    => $"{num1} + {num2} = {num1 + num2}";

static async Task<List<ChatMessage>> RunWorkflowAsync(Workflow workflow, List<ChatMessage> messages)
{
    string? lastExecutorId = null;

    StreamingRun run = await InProcessExecution.StreamAsync(workflow, messages);
    await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
    await foreach (WorkflowEvent @event in run.WatchStreamAsync())
    {
        switch (@event)
        {
            case AgentRunUpdateEvent e:
                {
                    if (e.ExecutorId != lastExecutorId)
                    {
                        lastExecutorId = e.ExecutorId;
                        Console.WriteLine();
                        WriteLine(e.Update.AuthorName ?? e.ExecutorId, ConsoleColor.Green);
                    }

                    Console.Write(e.Update.Text);
                    if (e.Update.Contents.OfType<FunctionCallContent>().FirstOrDefault() is FunctionCallContent call)
                    {
                        Console.WriteLine();
                        WriteLine($"Call '{call.Name}' with arguments: {JsonSerializer.Serialize(call.Arguments)}]", ConsoleColor.DarkGray);
                    }

                    break;
                }
            case WorkflowOutputEvent output:
                Separator();
                return output.As<List<ChatMessage>>()!;
            case ExecutorFailedEvent failedEvent:
                if (failedEvent.Data is Exception ex)
                {
                    WriteLine($"Error in agent {failedEvent.ExecutorId}: {ex}", ConsoleColor.Red);
                }

                break;
        }
    }

    return [];
}

static void WriteLine(string text, ConsoleColor color)
{
    ConsoleColor orgColor = Console.ForegroundColor;
    try
    {
        Console.ForegroundColor = color;
        Console.WriteLine(text);
    }
    finally
    {
        Console.ForegroundColor = orgColor;
    }
}
static void Separator()
{
    Console.WriteLine();
    WriteLine("".PadLeft(Console.WindowWidth, '-'), ConsoleColor.Gray);
    Console.WriteLine();
}


// Set up your chat client
builder.Services.AddChatClient(chatClient);



builder.AddWorkflow(name: "Handoff", (sp, key) =>
{
    return AgentWorkflowBuilder.CreateHandoffBuilderWith(intentAgent)
        .WithHandoffs(intentAgent, new[] { moviesAgent, musicAgent })
        .WithHandoffs(new[] { moviesAgent, musicAgent }, intentAgent)
        .Build();
}).AddAsAIAgent("Handoff");

// Register services for OpenAI responses and conversations (required for DevUI)
builder.Services.AddOpenAIResponses();
builder.Services.AddOpenAIConversations();

var app = builder.Build();

// Map endpoints for OpenAI responses and conversations (required for DevUI)
app.MapOpenAIResponses();
app.MapOpenAIConversations();

// DevUI UI
app.MapDevUI();

app.Run();
