import io.northcedar.phonehub.PanelProtocol;
import java.io.IOException;
import java.net.BindException;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.SocketException;
import java.net.SocketTimeoutException;
import java.util.Enumeration;
import java.util.HashSet;
import java.util.Set;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLServerSocket;
import javax.net.ssl.SSLSocket;

final class PhoneHotspotLink implements AutoCloseable {
    interface Request {
        boolean serve(SSLSocket client, Runnable markConnected) throws IOException;
    }

    private final SSLContext tls;
    private final InetAddress initialAddress;
    private final InetAddress initialPeer;
    private final String hotspotInterface;
    private final int port;
    private final ThreadPoolExecutor workers = new ThreadPoolExecutor(4, 4, 0, TimeUnit.SECONDS, new ArrayBlockingQueue<>(4));
    private final Set<SSLSocket> clients = new HashSet<>();
    private SSLServerSocket listener;
    private InetAddress boundAddress;
    private boolean enabled = true;
    private boolean closed;
    private long lastContact;

    PhoneHotspotLink(SSLContext tls, InetAddress address, InetAddress peer, int port, String hotspotInterface) {
        this.tls = tls;
        this.initialAddress = address;
        this.initialPeer = peer;
        this.port = port;
        this.hotspotInterface = hotspotInterface;
    }

    synchronized int control(int command) throws IOException {
        switch (command) {
            case PanelProtocol.PAUSE:
                enabled = false;
                disconnect();
                break;
            case PanelProtocol.RECONNECT:
                disconnect();
                enabled = true;
                break;
            case PanelProtocol.START:
                enabled = true;
                break;
            default:
                break;
        }
        refresh();
        if (!enabled) return PanelProtocol.PAUSED;
        if (listener == null) return PanelProtocol.NO_HOTSPOT;
        return lastContact != 0 && System.nanoTime() - lastContact < TimeUnit.SECONDS.toNanos(8)
            ? PanelProtocol.CONNECTED : PanelProtocol.WAITING;
    }

    void serve(long deadline, Request request) throws InterruptedException {
        while (deadline == Long.MAX_VALUE || System.nanoTime() < deadline) {
            SSLServerSocket current;
            synchronized (this) {
                if (closed) return;
                refresh();
                current = listener;
            }
            if (current == null) {
                Thread.sleep(400);
                continue;
            }
            SSLSocket client;
            try {
                client = (SSLSocket) current.accept();
            } catch (SocketTimeoutException timeout) {
                continue;
            } catch (IOException stopped) {
                // Hotspot interface teardown/rebind can abort accept() before current.isClosed() flips.
                synchronized (this) {
                    if (closed) return;
                    if (current == listener) disconnect();
                }
                Thread.sleep(400);
                continue;
            }
            synchronized (this) {
                if (current != listener || (hotspotInterface == null && !initialPeer.equals(client.getInetAddress()))) {
                    closeClient(client);
                    continue;
                }
                clients.add(client);
                try {
                    workers.execute(() -> handle(current, client, request));
                } catch (RejectedExecutionException busy) {
                    clients.remove(client);
                    closeClient(client);
                }
            }
        }
    }

    private void handle(SSLServerSocket owner, SSLSocket client, Request request) {
        try (SSLSocket connection = client) {
            if (request.serve(connection, () -> markConnected(owner))) close();
        } catch (IOException ignored) {
            // A disconnected or unauthenticated peer leaves the listener running.
        } finally {
            synchronized (this) { clients.remove(client); }
        }
    }

    private synchronized void markConnected(SSLServerSocket owner) {
        if (listener == owner) lastContact = System.nanoTime();
    }

    private void refresh() {
        if (!enabled || closed) return;
        InetAddress address = currentAddress();
        if (listener != null && !listener.isClosed() && address != null && address.equals(boundAddress)) return;
        disconnect();
        if (address == null) return;
        SSLServerSocket next = null;
        try {
            next = (SSLServerSocket) tls.getServerSocketFactory().createServerSocket();
            next.setEnabledProtocols(new String[] {"TLSv1.3", "TLSv1.2"});
            next.setReuseAddress(true);
            next.bind(new InetSocketAddress(address, port), 4);
            next.setSoTimeout(700);
            boundAddress = address;
            listener = next;
        } catch (IOException transitioning) {
            closeServer(next);
        }
    }

    private InetAddress currentAddress() {
        if (hotspotInterface == null) return initialAddress;
        try {
            InetAddress preferred = siteLocalIpv4(NetworkInterface.getByName(hotspotInterface));
            if (preferred != null) return preferred;
            Enumeration<NetworkInterface> all = NetworkInterface.getNetworkInterfaces();
            while (all != null && all.hasMoreElements()) {
                NetworkInterface adapter = all.nextElement();
                String name = adapter.getName();
                if (name == null || !name.matches("ap[A-Za-z0-9_]*")) continue;
                InetAddress found = siteLocalIpv4(adapter);
                if (found != null) return found;
            }
        } catch (SocketException ignored) {
            // Interface list can transiently fail while hotspot is toggling.
        }
        return null;
    }

    private static InetAddress siteLocalIpv4(NetworkInterface adapter) throws SocketException {
        if (adapter == null || !adapter.isUp()) return null;
        Enumeration<InetAddress> addresses = adapter.getInetAddresses();
        while (addresses.hasMoreElements()) {
            InetAddress address = addresses.nextElement();
            if (address instanceof Inet4Address && address.isSiteLocalAddress()) return address;
        }
        return null;
    }

    private void disconnect() {
        SSLServerSocket previous = listener;
        listener = null;
        boundAddress = null;
        lastContact = 0;
        closeServer(previous);
        for (SSLSocket client : clients) closeClient(client);
        clients.clear();
    }

    private static void closeServer(SSLServerSocket server) {
        if (server != null) {
            try { server.close(); } catch (IOException ignored) {}
        }
    }

    private static void closeClient(SSLSocket client) {
        try { client.close(); } catch (IOException ignored) {}
    }

    @Override public synchronized void close() {
        closed = true;
        try { disconnect(); }
        finally { workers.shutdownNow(); }
    }
}
