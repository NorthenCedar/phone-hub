import java.lang.reflect.Method;

final class PhoneHotspotClipboard {
    private boolean initialized;
    private Method readText;
    private Method writeText1;
    private Method writeText2;

    private void ensureInitialized() throws ReflectiveOperationException {
        if (initialized) return;
        // Reuse the bundled scrcpy build's Android-version-specific setup and clipboard wrapper.
        Class<?> looper = Class.forName("android.os.Looper");
        if (looper.getMethod("myLooper").invoke(null) == null) {
            looper.getMethod("prepareMainLooper").invoke(null);
        }
        Class.forName("com.genymobile.scrcpy.Workarounds").getMethod("apply").invoke(null);
        Class<?> device = Class.forName("com.genymobile.scrcpy.device.Device");
        readText = device.getMethod("getClipboardText");
        try { writeText1 = device.getMethod("setClipboardText", String.class); }
        catch (NoSuchMethodException ignored) {}
        try { writeText2 = device.getMethod("setClipboardText", String.class, boolean.class); }
        catch (NoSuchMethodException ignored) {}
        initialized = true;
    }

    synchronized String read() throws ReflectiveOperationException {
        ensureInitialized();
        return (String) readText.invoke(null);
    }

    synchronized boolean write(String text) throws ReflectiveOperationException {
        ensureInitialized();
        if (text == null) return false;
        if (writeText1 != null) {
            Object res = writeText1.invoke(null, text);
            return !(res instanceof Boolean) || (Boolean) res;
        }
        if (writeText2 != null) {
            Object res = writeText2.invoke(null, text, false);
            return !(res instanceof Boolean) || (Boolean) res;
        }
        return false;
    }
}
