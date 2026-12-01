package io.northcedar.phonehub;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Binder;
import android.os.Bundle;
import android.util.Base64;
import java.io.IOException;
import java.security.GeneralSecurityException;

public final class SetupProvider extends ContentProvider {
    private static final int ANDROID_SHELL_UID = 2000;

    @Override public boolean onCreate() { return true; }

    @Override public Bundle call(String method, String arg, Bundle extras) {
        if (Binder.getCallingUid() != ANDROID_SHELL_UID) throw new SecurityException("USB debugging is required");
        long caller = Binder.clearCallingIdentity();
        try {
            Bundle result = new Bundle();
            if ("key".equals(method)) {
                byte[] publicKey = PanelClient.identity().getCertificate().getPublicKey().getEncoded();
                result.putString("key", Base64.encodeToString(publicKey, Base64.NO_WRAP));
            } else if ("pair".equals(method) && extras != null) {
                int port = extras.getInt("port");
                String pin = extras.getString("fingerprint");
                PanelClient.request(port, pin, PanelProtocol.STATUS);
                if (!PanelClient.settings(getContext()).edit().putInt("port", port).putString("fingerprint", pin).commit()) {
                    throw new IllegalStateException("Could not save the controller pairing");
                }
                result.putBoolean("ready", true);
            } else {
                throw new IllegalArgumentException("Unknown setup request");
            }
            return result;
        } catch (GeneralSecurityException | IOException failure) {
            throw new IllegalStateException("Could not pair the PhoneHub controller", failure);
        } finally { Binder.restoreCallingIdentity(caller); }
    }

    @Override public Cursor query(Uri uri, String[] projection, String selection, String[] args, String sort) { throw new UnsupportedOperationException(); }
    @Override public String getType(Uri uri) { return null; }
    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String selection, String[] args) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri uri, String selection, String[] args) { throw new UnsupportedOperationException(); }
}
