import io.northcedar.phonehub.PanelProtocol;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetAddress;
import java.nio.charset.StandardCharsets;
import java.security.KeyFactory;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.PublicKey;
import java.security.spec.X509EncodedKeySpec;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.KeyManagerFactory;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;

public final class PhoneHubHotspot {
    private static final int MAGIC = 0x50483031;
    private static final int PING = 1;
    private static final int STOP = 2;
    private static final int MATCH_CLIPBOARD = 3;
    private static final int GET_CLIPBOARD = 4;
    private static final int SET_CLIPBOARD = 10;
    private static final int SECRET_LENGTH = 32;

    public static void main(String[] args) throws Exception {
        if (args.length != 4 && args.length != 5 && args.length != 7) {
            throw new IllegalArgumentException("Expected address, peer, port and session directory");
        }
        InetAddress address = InetAddress.getByName(args[0]);
        InetAddress peer = InetAddress.getByName(args[1]);
        int port = Integer.parseInt(args[2]);
        String directory = args[3];
        boolean installed = args.length >= 5 && args[4].equals("installed");
        String hotspotInterface = args.length == 7 && installed ? args[6] : null;
        if (hotspotInterface != null && !hotspotInterface.matches("ap[A-Za-z0-9_]*")) {
            throw new IllegalArgumentException("Invalid hotspot interface");
        }
        if (address.isAnyLocalAddress() || address.isMulticastAddress() || port < 1024 || port > 65535) {
            throw new IllegalArgumentException("Invalid local endpoint");
        }

        byte[] secret = new byte[SECRET_LENGTH];
        try (DataInputStream input = new DataInputStream(new FileInputStream(directory + "/token.bin"))) {
            input.readFully(secret);
            if (input.read() != -1) {
                throw new IOException("Invalid token length");
            }
        }
        SSLContext tls = loadIdentity(directory + "/identity.p12");
        PhoneHotspotClipboard clipboard = new PhoneHotspotClipboard();
        PhoneHotspotFiles files = new PhoneHotspotFiles();
        try { clipboard.read(); } catch (ReflectiveOperationException | LinkageError | RuntimeException ignored) {}
        long deadline = installed ? Long.MAX_VALUE : System.nanoTime() + TimeUnit.MINUTES.toNanos(15);
        try (PhoneHotspotLink link = new PhoneHotspotLink(tls, address, peer, port, hotspotInterface)) {
            link.control(PanelProtocol.START);
            try (PhoneHotspotPanel panel = hotspotInterface == null ? null :
                    new PhoneHotspotPanel(tls, Integer.parseInt(args[5]), readPanelKey(directory), link)) {
                System.out.println("READY");
                link.serve(deadline, (client, connected) -> respond(client, secret, clipboard, files, connected));
            }
        }
    }

    private static PublicKey readPanelKey(String directory) throws Exception {
        byte[] key;
        try (FileInputStream file = new FileInputStream(directory + "/panel.der")) {
            key = file.readNBytes(161);
            if (key.length == 0 || key.length > 160) throw new IOException("Invalid panel public key");
        }
        return KeyFactory.getInstance("EC").generatePublic(new X509EncodedKeySpec(key));
    }

    private static SSLContext loadIdentity(String path) throws Exception {
        char[] password = "phonehub-hotspot".toCharArray();
        KeyStore keys = KeyStore.getInstance("PKCS12");
        try (FileInputStream input = new FileInputStream(path)) {
            keys.load(input, password);
        }
        KeyManagerFactory factory = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        factory.init(keys, password);
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(factory.getKeyManagers(), null, null);
        return tls;
    }

    private static boolean respond(SSLSocket client, byte[] secret, PhoneHotspotClipboard clipboard,
            PhoneHotspotFiles files, Runnable markConnected) throws IOException {
        client.setSoTimeout(3000);
        client.startHandshake();
        DataInputStream input = new DataInputStream(client.getInputStream());
        if (input.readInt() != MAGIC) {
            return false;
        }
        byte[] presentedSecret = new byte[SECRET_LENGTH];
        input.readFully(presentedSecret);
        if (!MessageDigest.isEqual(secret, presentedSecret)) {
            return false;
        }
        int command = input.readUnsignedByte();
        if (command < PING || command > PhoneHotspotFiles.UPLOAD_FILE) {
            return false;
        }
        byte[] challenge = new byte[32];
        input.readFully(challenge);
        if (command == GET_CLIPBOARD || command == SET_CLIPBOARD) markConnected.run();
        DataOutputStream output = new DataOutputStream(client.getOutputStream());
        if (command == SET_CLIPBOARD || command == PhoneHotspotFiles.UPLOAD_FILE) {
            String[] arguments = readArguments(input);
            handleUpload(input, output, challenge, command, arguments, clipboard, files);
            return false;
        }
        if (command >= GET_CLIPBOARD) {
            String[] arguments = readArguments(input);
            writeTransfer(output, challenge, command, arguments, clipboard, files);
            return false;
        }
        int clipboardStatus = 0;
        if (command == MATCH_CLIPBOARD) {
            int size = input.readUnsignedByte();
            if (size < 1 || size > 128) {
                return false;
            }
            byte[] marker = new byte[size];
            input.readFully(marker);
            try {
                clipboardStatus = new String(marker, StandardCharsets.UTF_8).equals(clipboard.read()) ? 1 : 0;
            } catch (ReflectiveOperationException | LinkageError | RuntimeException error) {
                System.err.println("Clipboard probe unavailable: " + error.getClass().getSimpleName());
                clipboardStatus = 2;
            }
        }
        output.writeInt(MAGIC);
        output.write(challenge);
        if (command == MATCH_CLIPBOARD) {
            output.writeByte(clipboardStatus);
        }
        output.flush();
        return command == STOP;
    }

    private static String[] readArguments(DataInputStream input) throws IOException {
        int count = input.readUnsignedByte();
        if (count > 40) throw new IOException("Too many arguments");
        String[] result = new String[count];
        for (int index = 0; index < count; index++) {
            int size = input.readUnsignedShort();
            if (size > 4096) throw new IOException("Argument is too large");
            byte[] bytes = new byte[size];
            input.readFully(bytes);
            result[index] = new String(bytes, StandardCharsets.UTF_8);
        }
        return result;
    }

    private static void writeTransfer(DataOutputStream output, byte[] challenge, int command, String[] args,
            PhoneHotspotClipboard clipboard, PhoneHotspotFiles files) throws IOException {
        output.writeInt(MAGIC);
        output.write(challenge);
        OutputStream framed = new OutputStream() {
            @Override public void write(int value) throws IOException {
                output.writeInt(1);
                output.write(value);
            }
            @Override public void write(byte[] bytes, int offset, int length) throws IOException {
                for (int i = 0; i < length; i += 65536) {
                    int piece = Math.min(length - i, 65536);
                    output.writeInt(piece);
                    output.write(bytes, offset + i, piece);
                }
            }
        };
        try {
            if (command == GET_CLIPBOARD) {
                if (args.length != 0) throw new IOException("Unexpected clipboard arguments");
                String text = clipboard.read();
                if (text != null && text.length() <= 262144) framed.write(text.getBytes(StandardCharsets.UTF_8));
            } else {
                files.write(command, args, framed);
            }
        } catch (Exception | LinkageError failure) {
            output.writeInt(-1);
            output.flush();
            return;
        }
        output.writeInt(0);
        output.flush();
    }

    private static void handleUpload(DataInputStream input, DataOutputStream output, byte[] challenge,
            int command, String[] args, PhoneHotspotClipboard clipboard, PhoneHotspotFiles files) throws IOException {
        boolean ok = false;
        try {
            if (command == SET_CLIPBOARD) {
                if (args.length != 0) throw new IOException("Unexpected clipboard arguments");
                ByteArrayOutputStream textBytes = new ByteArrayOutputStream();
                byte[] buffer = new byte[65536];
                while (true) {
                    int count = input.readInt();
                    if (count == 0) break;
                    if (count < 0 || count > buffer.length || textBytes.size() + count > 262144)
                        throw new IOException("Clipboard payload too large");
                    input.readFully(buffer, 0, count);
                    textBytes.write(buffer, 0, count);
                }
                ok = clipboard.write(new String(textBytes.toByteArray(), StandardCharsets.UTF_8));
            } else if (command == PhoneHotspotFiles.UPLOAD_FILE) {
                files.receiveFile(args, input);
                ok = true;
            }
        } catch (Exception | LinkageError failure) {
            ok = false;
        }
        output.writeInt(MAGIC);
        output.write(challenge);
        output.writeInt(ok ? 0 : -1);
        output.flush();
    }
}
