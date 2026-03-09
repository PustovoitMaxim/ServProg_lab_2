using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    static async Task Main(string[] args)
    {
        string[] prefixes = { "http://localhost:8080/" };
        string rootDirectory = args.Length > 0 ? args[0] : null;
        await SimpleListenerExampleAsync(prefixes, rootDirectory);
    }

    static async Task SimpleListenerExampleAsync(string[] prefixes, string rootDirectory = null)
    {
        if (!HttpListener.IsSupported)
        {
            Console.WriteLine("Windows XP SP2 or Server 2003 is required to use the HttpListener class.");
            return;
        }
        if (prefixes == null || prefixes.Length == 0)
            throw new ArgumentException("prefixes");

        rootDirectory = rootDirectory ?? Directory.GetCurrentDirectory();
        string logFile = "requests.log";
        object logLock = new object();

        using (HttpListener listener = new HttpListener())
        {
            foreach (string s in prefixes)
                listener.Prefixes.Add(s);

            listener.Start();
            Console.WriteLine($"Listening... (root: {rootDirectory})");
            Console.WriteLine("Press Ctrl+C to stop.");

            var activeTasks = new List<Task>();
            var shutdownTokenSource = new CancellationTokenSource();
            var shutdownToken = shutdownTokenSource.Token;

            using (var ctrlC = new ManualResetEventSlim(false))
            {
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true; 
                    ctrlC.Set();
                };


                var listenerTask = Task.Run(async () =>
                {
                    while (!shutdownToken.IsCancellationRequested)
                    {
                        try
                        {
                            HttpListenerContext context = await listener.GetContextAsync().ConfigureAwait(false);
                            Task requestTask = ProcessRequestAsync(context, rootDirectory, logFile, logLock);

                            lock (activeTasks)
                            {
                                activeTasks.Add(requestTask);
                            }

                            
                            _ = requestTask.ContinueWith(t =>
                            {
                                lock (activeTasks)
                                {
                                    activeTasks.Remove(t);
                                }
                            }, TaskContinuationOptions.ExecuteSynchronously);
                        }
                        catch (HttpListenerException) when (!listener.IsListening)
                        {
                           
                            break;
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Listener error: {ex}");
                            break;
                        }
                    }
                });

                
                ctrlC.Wait();
                Console.WriteLine("Shutting down...");

                
                listener.Stop();
                shutdownTokenSource.Cancel();

                
                await listenerTask.ConfigureAwait(false);

                
                Task[] tasksToWait;
                lock (activeTasks)
                {
                    tasksToWait = activeTasks.ToArray();
                }
                if (tasksToWait.Length > 0)
                {
                    Console.WriteLine($"Waiting for {tasksToWait.Length} requests to complete...");
                    await Task.WhenAll(tasksToWait).ConfigureAwait(false);
                }

                Console.WriteLine("Server stopped.");
            }
        }
    }

    static async Task ProcessRequestAsync(HttpListenerContext context, string rootDirectory, string logFile, object logLock)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;

        int statusCode = 200;
        try
        {
            string path = request.Url.AbsolutePath.TrimStart('/');
            string fullPath = Path.GetFullPath(Path.Combine(rootDirectory, path));

            if (!fullPath.StartsWith(rootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 404;
                response.StatusDescription = "Not Found";
                await WriteErrorResponseAsync(response, "404 - Not Found").ConfigureAwait(false);
                statusCode = 404;
            }
            else if (File.Exists(fullPath))
            {
                await ServeFileAsync(response, fullPath).ConfigureAwait(false);
                statusCode = 200;
            }
            else
            {
                response.StatusCode = 404;
                response.StatusDescription = "Not Found";
                await WriteErrorResponseAsync(response, "404 - Not Found").ConfigureAwait(false);
                statusCode = 404;
            }
        }
        catch (Exception ex)
        {
            response.StatusCode = 500;
            response.StatusDescription = "Internal Server Error";
            await WriteErrorResponseAsync(response, "500 - Internal Server Error").ConfigureAwait(false);
            statusCode = 500;
            Console.WriteLine($"Error: {ex}");
        }
        finally
        {
            LogRequest(request, statusCode, logFile, logLock);
            response.OutputStream.Close();
        }
    }

    static async Task ServeFileAsync(HttpListenerResponse response, string filePath)
    {
        string extension = Path.GetExtension(filePath);
        string mime = extension switch
        {
            ".html" or ".htm" => "text/html",
            ".css" => "text/css",
            ".js" => "application/javascript",
            ".json" => "application/json",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".ico" => "image/x-icon",
            ".txt" => "text/plain",
            _ => "application/octet-stream"
        };
        response.ContentType = mime;

        byte[] buffer = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);
        response.ContentLength64 = buffer.Length;
        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
    }

    static async Task WriteErrorResponseAsync(HttpListenerResponse response, string message)
    {
        byte[] buffer = Encoding.UTF8.GetBytes($"<html><body><h1>{message}</h1></body></html>");
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = buffer.Length;
        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
    }

    static void LogRequest(HttpListenerRequest request, int statusCode, string logFile, object logLock)
    {
        string ip = request.RemoteEndPoint?.Address?.ToString() ?? "unknown";
        string path = request.Url.AbsolutePath;
        string date = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string logLine = $"{date} | IP: {ip} | Path: {path} | Code: {statusCode}";

        lock (logLock)
        {
            File.AppendAllLines(logFile, new[] { logLine });
        }
        Console.WriteLine(logLine);
    }
}