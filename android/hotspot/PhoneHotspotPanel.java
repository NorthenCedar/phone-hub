import io.northcedar.phonehub.PanelProtocol;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.SocketTimeoutException;
import java.security.GeneralSecurityException;
import java.security.PublicKey;
import java.security.SecureRandom;
import java.security.Signature;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLServerSocket;
import javax.net.ssl.SSLSocket;

final class PhoneHotspotPanel implements AutoCloseable {
    private final SSLServerSocket listener;
    private final SecureRandom random = new SecureRandom();
    private final PublicKey appKey;
    private final PhoneHotspotLink link;
    private SSLSocket owner;
    private boolean bootWindow = true;
    private final long bootDeadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(40);

    PhoneHotspotPanel(SSLContext tls, int port, PublicKey appKey, PhoneHotspotLink link) throws IOException {
        this.appKey = appKey;
        this.link = link;
        listener = (SSLServerSocket) tls.getServerSocketFactory().createServerSocket();
        try {
            listener.setEnabledProtocols(new String[] {"TLSv1.3", "TLSv1.2"});
            listener.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), port), 4);
            listener.setSoTimeout(600);
        } catch (IOException failure) {
            listener.close();
            throw failure;
        }
        Thread server = new Thread(this::listen, "PhoneHub panel");
        server.setDaemon(true);
        server.start();
    }

    private void listen() {
        while (!listener.isClosed()) {
            SSLSocket socket = null;
            try {
                expireBootstrap();
                socket = (SSLSocket) listener.accept();
                socket.setSoTimeout(2000);
                socket.startHandshake();
                DataOutputStream out = new DataOutputStream(socket.getOutputStream());
                DataInputStream in = new DataInputStream(socket.getInputStream());
                if (in.readInt() != PanelProtocol.MAGIC) continue;
                int command = in.readUnsignedByte();
                if (command > PanelProtocol.LEASE) continue;

                byte[] nonce = new byte[32];
                random.nextBytes(nonce);
                out.write(nonce);
                out.flush();
                int length = in.readUnsignedByte();
                if (length < 1 || length > 96) continue;
                byte[] proof = new byte[length];
                in.readFully(proof);
                Signature verifier = Signature.getInstance("SHA256withECDSA");
                verifier.initVerify(appKey);
                PanelProtocol.signMessage(verifier, command, nonce);
                if (!verifier.verify(proof)) continue;
                if (command == PanelProtocol.LEASE) {
                    takeOwnership(socket, in, out);
                    socket = null;
                    continue;
                }
                out.writeByte(control(command));
                out.flush();
            } catch (SocketTimeoutException idle) {
                // Give the bootstrap window a chance to expire without incoming requests.
            } catch (IOException | GeneralSecurityException ignored) {
                // Failed requests leave the current data session unchanged.
            } finally {
                close(socket);
            }
        }
    }

    private synchronized int control(int command) throws IOException {
        if (command == PanelProtocol.PAUSE) {
            bootWindow = false;
            SSLSocket previous = owner;
            owner = null;
            close(previous);
            return link.control(PanelProtocol.PAUSE);
        }
        return link.control(command == PanelProtocol.RECONNECT && owner != null ? command : PanelProtocol.STATUS);
    }

    private synchronized void expireBootstrap() throws IOException {
        if (bootWindow && System.nanoTime() >= bootDeadline) {
            bootWindow = false;
            link.control(PanelProtocol.PAUSE);
        }
    }

    private synchronized void takeOwnership(SSLSocket socket, DataInputStream in, DataOutputStream out) throws IOException {
        try {
            int state = link.control(PanelProtocol.START);
            out.writeByte(state);
            out.flush();
            socket.setSoTimeout(0);
        } catch (IOException failure) {
            if (owner == null && !bootWindow) link.control(PanelProtocol.PAUSE);
            throw failure;
        }
        bootWindow = false;
        SSLSocket previous = owner;
        owner = socket;
        close(previous);
        Thread watch = new Thread(() -> {
            try { in.read(); } catch (IOException ignored) {}
            finally { release(socket); }
        }, "PhoneHub app lifetime");
        watch.setDaemon(true);
        watch.start();
    }

    private synchronized void release(SSLSocket socket) {
        close(socket);
        if (owner != socket) return;
        owner = null;
        try { link.control(PanelProtocol.PAUSE); } catch (IOException ignored) {}
    }

    private static void close(SSLSocket socket) {
        if (socket != null) {
            try { socket.close(); } catch (IOException ignored) {}
        }
    }

    @Override public synchronized void close() throws IOException {
        listener.close();
        close(owner);
        owner = null;
    }
}
