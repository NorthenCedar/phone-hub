using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

public static class PhoneHotspotTransport
{
    private static readonly byte[] Magic = { 0x50, 0x48, 0x30, 0x31 };

    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    public static string Ping(string local, string peer, int port, byte[] pin, byte[] secret, bool stop) =>
        Exchange(local, peer, port, pin, secret, stop ? (byte)2 : (byte)1, null).Protocol;

    public static bool ClipboardMatches(string local, string peer, int port, byte[] pin, byte[] secret, string marker)
    {
        byte[] markerBytes = Encoding.UTF8.GetBytes(marker);
        if (markerBytes.Length < 1 || markerBytes.Length > 128)
            throw new ArgumentException("The clipboard test marker must be between 1 and 128 UTF-8 bytes.");
        int status = Exchange(local, peer, port, pin, secret, 3, markerBytes).Status;
        return status switch
        {
            0 => false,
            1 => true,
            2 => throw new InvalidOperationException("The phone could not read its clipboard."),
            _ => throw new InvalidDataException("The phone did not return a clipboard result.")
        };
    }

    public static void Transfer(string local, string peer, int port, byte[] pin, byte[] secret, byte command,
        string[] arguments, Stream target, long limit, int timeoutSeconds, CancellationToken cancel, Action progress) =>
        Transfer(local, peer, port, pin, secret, command, arguments, target, limit,
            TimeSpan.FromSeconds(timeoutSeconds), cancel, progress);

    public static void Transfer(string local, string peer, int port, byte[] pin, byte[] secret, byte command,
        string[] arguments, Stream target, long limit, TimeSpan timeout, CancellationToken cancel, Action progress)
    {
        arguments ??= Array.Empty<string>();
        byte[] encoded;
        using (var request = new MemoryStream())
        {
            if (arguments.Length > 40) throw new ArgumentException("Too many hotspot arguments.");
            request.WriteByte((byte)arguments.Length);
            foreach (string argument in arguments)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(argument);
                if (bytes.Length > 4096) throw new ArgumentException("A hotspot request argument is too long.");
                request.WriteByte((byte)(bytes.Length >> 8));
                request.WriteByte((byte)bytes.Length);
                request.Write(bytes);
            }
            encoded = request.ToArray();
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(timeout);
        Exchange(local, peer, port, pin, secret, command, encoded, false, tls =>
        {
            byte[] header = new byte[4];
            byte[] buffer = new byte[65536];
            long received = 0;
            while (true)
            {
                tls.ReadExactlyAsync(header, deadline.Token).AsTask().GetAwaiter().GetResult();
                int count = BinaryPrimitives.ReadInt32BigEndian(header);
                if (count == 0) return;
                if (count < 0 || count > buffer.Length) throw new IOException("手机没有完成此次操作。");
                if (count > limit - received)
                {
                    var failure = new IOException("要读取的内容太大。可以选择保存原文件。");
                    failure.Data["PhoneFileReadLimit"] = true;
                    throw failure;
                }
                tls.ReadExactlyAsync(buffer.AsMemory(0, count), deadline.Token).AsTask().GetAwaiter().GetResult();
                target.Write(buffer, 0, count);
                received += count;
                progress?.Invoke();
            }
        }, deadline.Token);
    }

    public static void Upload(string local, string peer, int port, byte[] pin, byte[] secret, byte command,
        string[] arguments, Stream source, long limit, TimeSpan timeout, CancellationToken cancel, Action progress)
    {
        if (pin.Length != 32 || secret.Length != 32)
            throw new ArgumentException("Expected a 32-byte fingerprint and session token.");

        arguments ??= Array.Empty<string>();
        byte[] encodedArgs = EncodeArguments(arguments);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(timeout);
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        socket.Client.Bind(new IPEndPoint(IPAddress.Parse(local), 0));
        socket.ConnectAsync(IPAddress.Parse(peer), port, deadline.Token).AsTask().GetAwaiter().GetResult();
        using var tls = new SslStream(socket.GetStream(), false, (_, certificate, _, _) =>
            certificate != null && CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(certificate.GetRawCertData()), pin));
        tls.ReadTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 3000, 60000);
        tls.WriteTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 3000, 60000);
        tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "PhoneHub Hotspot",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, deadline.Token).GetAwaiter().GetResult();

        byte[] challenge = RandomNumberGenerator.GetBytes(32);
        tls.Write(Magic);
        tls.Write(secret);
        tls.WriteByte(command);
        tls.Write(challenge);
        tls.Write(encodedArgs);

        byte[] header = new byte[4];
        byte[] buffer = new byte[65536];
        long sent = 0;
        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            int count = source.Read(buffer, 0, buffer.Length);
            if (count <= 0) break;
            if (count > limit - sent) throw new IOException("上传内容超出大小限制。");
            BinaryPrimitives.WriteInt32BigEndian(header, count);
            tls.Write(header);
            tls.Write(buffer, 0, count);
            sent += count;
            progress?.Invoke();
        }
        BinaryPrimitives.WriteInt32BigEndian(header, 0);
        tls.Write(header);
        tls.Flush();

        byte[] reply = new byte[Magic.Length + challenge.Length + 4];
        tls.ReadExactlyAsync(reply, deadline.Token).AsTask().GetAwaiter().GetResult();
        if (!reply.AsSpan(0, Magic.Length).SequenceEqual(Magic) ||
            !reply.AsSpan(Magic.Length, challenge.Length).SequenceEqual(challenge))
            throw new InvalidDataException("The phone returned an invalid hotspot upload response.");
        int status = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(Magic.Length + challenge.Length, 4));
        if (status != 0) throw new IOException("手机未能完成写入操作。");
    }

    private static byte[] EncodeArguments(string[] arguments)
    {
        using var request = new MemoryStream();
        if (arguments.Length > 40) throw new ArgumentException("Too many hotspot arguments.");
        request.WriteByte((byte)arguments.Length);
        foreach (string argument in arguments)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(argument);
            if (bytes.Length > 4096) throw new ArgumentException("A hotspot request argument is too long.");
            request.WriteByte((byte)(bytes.Length >> 8));
            request.WriteByte((byte)bytes.Length);
            request.Write(bytes);
        }
        return request.ToArray();
    }

    private static (string Protocol, int Status) Exchange(string local, string peer, int port, byte[] pin, byte[] secret,
        byte command, byte[] payload, bool sized = true, Action<SslStream> receive = null, CancellationToken cancel = default)
    {
        if (pin.Length != 32 || secret.Length != 32)
            throw new ArgumentException("Expected a 32-byte fingerprint and session token.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        socket.Client.Bind(new IPEndPoint(IPAddress.Parse(local), 0));
        socket.ConnectAsync(IPAddress.Parse(peer), port, timeout.Token).AsTask().GetAwaiter().GetResult();
        using var tls = new SslStream(socket.GetStream(), false, (_, certificate, _, _) =>
            certificate != null && CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(certificate.GetRawCertData()), pin));
        tls.ReadTimeout = 3500;
        tls.WriteTimeout = 3500;
        tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "PhoneHub Hotspot",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, timeout.Token).GetAwaiter().GetResult();

        byte[] challenge = RandomNumberGenerator.GetBytes(32);
        tls.Write(Magic);
        tls.Write(secret);
        tls.WriteByte(command);
        tls.Write(challenge);
        if (payload != null)
        {
            if (sized) tls.WriteByte((byte)payload.Length);
            tls.Write(payload);
        }
        tls.Flush();

        byte[] reply = new byte[Magic.Length + challenge.Length];
        tls.ReadExactlyAsync(reply, timeout.Token).AsTask().GetAwaiter().GetResult();
        if (!reply.AsSpan(0, Magic.Length).SequenceEqual(Magic) ||
            !reply.AsSpan(Magic.Length).SequenceEqual(challenge))
            throw new InvalidDataException("The phone returned an invalid hotspot probe response.");
        receive?.Invoke(tls);
        return (tls.SslProtocol.ToString(), payload != null && sized ? tls.ReadByte() : -1);
    }
}
