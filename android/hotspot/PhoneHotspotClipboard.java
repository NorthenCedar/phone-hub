import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.Base64;

public final class PhoneHotspotClipboard {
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

    public static void main(String[] args) throws Exception {
        PhoneHotspotClipboard clip = new PhoneHotspotClipboard();
        clip.ensureInitialized();
        System.out.println("READY");
        System.out.flush();
        BufferedReader reader = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII));
        String line;
        while ((line = reader.readLine()) != null) {
            if (line.isEmpty()) continue;
            if (line.equals("QUIT")) break;
            if (line.equals("GET")) {
                try {
                    String current = clip.read();
                    String encoded = Base64.getEncoder().encodeToString(
                        (current == null ? "" : current).getBytes(StandardCharsets.UTF_8));
                    System.out.println("VAL:" + encoded);
                } catch (Throwable ignored) {
                    System.out.println("ERR");
                }
                System.out.flush();
                continue;
            }
            if (line.startsWith("SET:")) {
                try {
                    byte[] raw = Base64.getDecoder().decode(line.substring(4));
                    if (raw.length > 262144) {
                        System.out.println("ERR");
                    } else {
                        String text = new String(raw, StandardCharsets.UTF_8);
                        String current = null;
                        try { current = clip.read(); } catch (Throwable ignored) {}
                        if (text.equals(current)) {
                            System.out.println("SAME");
                        } else {
                            System.out.println(clip.write(text) ? "OK" : "ERR");
                        }
                    }
                } catch (Throwable ignored) {
                    System.out.println("ERR");
                }
                System.out.flush();
            }
        }
    }
}
