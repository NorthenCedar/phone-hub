package io.northcedar.phonehub;

import java.security.Signature;

public final class PanelProtocol {
    public static final int MAGIC = 0x50484331;
    public static final int STATUS = 0;
    public static final int START = 1;
    public static final int PAUSE = 2;
    public static final int RECONNECT = 3;
    public static final int LEASE = 4;

    public static final int PAUSED = 0;
    public static final int NO_HOTSPOT = 1;
    public static final int WAITING = 2;
    public static final int CONNECTED = 3;

    private PanelProtocol() {}

    public static void signMessage(Signature signature, int command, byte[] nonce)
            throws java.security.SignatureException {
        signature.update(new byte[] { 0x50, 0x48, 0x43, 0x31, (byte) command });
        signature.update(nonce);
    }
}
