using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// 管道/重定向下 .NET 默认用系统 ANSI 代码页（中文 Windows = GBK）——stderr 日志与非 ASCII
// 警告会乱码。显式 UTF-8（stdout 的 MCP 协议帧本身由 SDK 按 spec 用 UTF-8 处理）。
Console.OutputEncoding = Encoding.UTF8;

var builder = Host.CreateApplicationBuilder(args);

// Configure all logs to go to stderr (stdout is used for the MCP protocol messages).
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

// Add the MCP services: the transport to use (stdio) and the tools to register.
builder.Services
	.AddMcpServer()
	.WithStdioServerTransport()
	.WithTools<LiteratureTools>();

await builder.Build().RunAsync();