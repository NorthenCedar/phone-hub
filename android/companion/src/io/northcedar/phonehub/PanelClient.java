package io.northcedar.phonehub;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.security.GeneralSecurityException;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.Signature;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.Map;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

final class PanelClient {
    static final int UNCONFIGURED = -2;
    static final int UNAVAILABLE = -1;
    private static final String KEY_ALIAS = "PhoneHub.Control.v1";

    static SharedPreferences settings(Context context) {
        return context.getSharedPreferences("hotspot_panel", Context.MODE_PRIVATE);
    }

    static synchronized KeyStore.PrivateKeyEntry identity() throws GeneralSecurityException, IOException {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (!store.containsAlias(KEY_ALIAS)) {
            KeyPairGenerator key = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore");
            key.initialize(new KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256).build());
            key.generateKeyPair();
        }
        return (KeyStore.PrivateKeyEntry) store.getEntry(KEY_ALIAS, null);
    }

    static int request(Context context, int command) {
        Map<String, ?> values = settings(context).getAll();
        if (!(values.get("port") instanceof Integer) || !(values.get("fingerprint") instanceof String)) {
            return UNCONFIGURED;
        }
        try {
            return request((Integer) values.get("port"), (String) values.get("fingerprint"), command);
        } catch (GeneralSecurityException | IOException failure) { return UNAVAILABLE; }
    }

    static int request(int port, String fingerprint, int command) throws GeneralSecurityException, IOException {
        try (SSLSocket socket = connect(port, fingerprint, command)) { return readStatus(socket); }
    }

    static SSLSocket openLease(Context context) throws GeneralSecurityException, IOException {
        Map<String, ?> values = settings(context).getAll();
        if (!(values.get("port") instanceof Integer) || !(values.get("fingerprint") instanceof String)) {
            throw new IOException("PhoneHub is not paired");
        }
        SSLSocket socket = connect((Integer) values.get("port"), (String) values.get("fingerprint"), PanelProtocol.LEASE);
        try {
            if (readStatus(socket) == PanelProtocol.PAUSED) throw new IOException("PhoneHub rejected the connection");
            socket.setSoTimeout(0);
            return socket;
        } catch (IOException failure) { socket.close(); throw failure; }
    }

    private static int readStatus(SSLSocket socket) throws IOException {
        int state = new DataInputStream(socket.getInputStream()).readUnsignedByte();
        if (state > PanelProtocol.CONNECTED) throw new IOException("Invalid PhoneHub state");
        return state;
    }

    private static SSLSocket connect(int port, String fingerprint, int command) throws GeneralSecurityException, IOException {
        if (port < 1024 || port > 65535 || fingerprint == null || !fingerprint.matches("[0-9A-Fa-f]{64}")) {
            throw new IllegalArgumentException("Invalid control endpoint");
        }
        byte[] pin = new byte[32];
        for (int i = 0; i < pin.length; i++) pin[i] = (byte) Integer.parseInt(fingerprint.substring(i * 2, i * 2 + 2), 16);
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(null, new TrustManager[] { new X509TrustManager() {
            @Override public void checkClientTrusted(X509Certificate[] ignored, String authType) throws CertificateException {
                throw new CertificateException("Client certificates are not used");
            }
            @Override public void checkServerTrusted(X509Certificate[] chain, String authType) throws CertificateException {
                try {
                    if (chain == null || chain.length == 0 || !MessageDigest.isEqual(pin,
                        MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded()))) {
                        throw new CertificateException("PhoneHub controller identity changed");
                    }
                } catch (java.security.NoSuchAlgorithmException impossible) { throw new CertificateException(impossible); }
            }
            @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        } }, null);

        SSLSocket socket = (SSLSocket) tls.getSocketFactory().createSocket();
        try {
            socket.setEnabledProtocols(new String[] {"TLSv1.3", "TLSv1.2"});
            socket.connect(new InetSocketAddress("127.0.0.1", port), 1000);
            socket.setSoTimeout(2200);
            socket.startHandshake();
            DataOutputStream out = new DataOutputStream(socket.getOutputStream());
            DataInputStream in = new DataInputStream(socket.getInputStream());
            out.writeInt(PanelProtocol.MAGIC);
            out.writeByte(command);
            out.flush();
            byte[] nonce = new byte[32];
            in.readFully(nonce);
            Signature signature = Signature.getInstance("SHA256withECDSA");
            signature.initSign(identity().getPrivateKey());
            PanelProtocol.signMessage(signature, command, nonce);
            byte[] proof = signature.sign();
            out.writeByte(proof.length);
            out.write(proof);
            out.flush();
            return socket;
        } catch (GeneralSecurityException | IOException | RuntimeException failure) {
            try { socket.close(); } catch (IOException closeError) { failure.addSuppressed(closeError); }
            throw failure;
        }
    }
}
