import java.io.DataInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.TimeUnit;

final class PhoneHotspotFiles {
    static final int ALBUMS = 5;
    static final int DIRECTORY = 6;
    static final int FILE = 7;
    static final int THUMBNAILS = 8;
    static final int NOTIFICATIONS = 9;
    static final int UPLOAD_FILE = 11;
    private static final String ROOT = "/storage/emulated/0";
    private static final String MEDIA_URI = "content://media/external/images/media";

    private final File canonicalRoot = new File(ROOT).getCanonicalFile();

    PhoneHotspotFiles() throws IOException {}

    void write(int operation, String[] arguments, OutputStream out) throws Exception {
        switch (operation) {
            case ALBUMS:
                requireCount(arguments, 0);
                mediaQuery(out, "_data:bucket_display_name:datetaken:date_added:date_modified", null);
                return;
            case DIRECTORY:
                requireCount(arguments, 2);
                if (!arguments[1].equals("0") && !arguments[1].equals("1")) {
                    throw new IOException("Invalid directory metadata flag");
                }
                directory(arguments[0], arguments[1].equals("1"), out);
                return;
            case FILE:
                requireCount(arguments, 1);
                try (InputStream input = new FileInputStream(sharedFile(arguments[0]))) {
                    copy(input, out);
                }
                return;
            case THUMBNAILS:
                if (arguments.length < 1 || arguments.length > 40) {
                    throw new IOException("Invalid thumbnail batch size");
                }
                for (String path : arguments) {
                    if (!isSharedPath(path)) throw new IOException("Invalid thumbnail path");
                }
                PhoneThumbnails.write(arguments, out);
                return;
            case NOTIFICATIONS:
                requireCount(arguments, 0);
                notifications(out);
                return;
            default:
                throw new IOException("Unsupported file operation");
        }
    }

    private static void requireCount(String[] arguments, int expected) throws IOException {
        if (arguments.length != expected) throw new IOException("Invalid argument count");
    }

    private void directory(String path, boolean includePhotoDates, OutputStream out) throws Exception {
        File[] entries = sharedFile(path).listFiles();
        if (entries == null) throw new IOException("Directory unavailable");
        text(out, "LLDIR2\0");
        for (File entry : entries) {
            String name = path + "/" + entry.getName();
            if (!isSharedPath(name) || !isCanonicalChild(name, entry)) continue;
            if (entry.isDirectory()) text(out, "D" + name + "\0");
            else if (entry.isFile()) text(out, "F" + Math.max(0, entry.lastModified() / 1000) + " " + name + "\0");
        }
        out.write(0);
        if (includePhotoDates && !path.equals(ROOT)) {
            String relative = path.substring(ROOT.length() + 1).replace("'", "''");
            mediaQuery(out, "_data:datetaken:date_added:date_modified", "relative_path='" + relative + "/'");
        }
    }

    private File sharedFile(String path) throws IOException {
        if (!isSharedPath(path)) throw new IOException("Outside shared storage");
        File file = new File(path);
        if (!isCanonicalChild(path, file)) throw new IOException("Invalid shared path");
        return file;
    }

    private boolean isCanonicalChild(String path, File file) throws IOException {
        return file.getCanonicalFile().equals(new File(canonicalRoot.getPath() + path.substring(ROOT.length())));
    }

    private static boolean isSharedPath(String path) {
        if (path.equals(ROOT)) return true;
        if (!path.startsWith(ROOT + "/") || path.endsWith("/") || path.contains("//") || path.indexOf('\0') >= 0) return false;
        String relative = path.substring(ROOT.length() + 1);
        for (String part : relative.split("/")) {
            if (part.equals(".") || part.equals("..")) return false;
        }
        String lower = relative.toLowerCase(Locale.ROOT);
        return !lower.equals("android/data") && !lower.startsWith("android/data/") &&
            !lower.equals("android/obb") && !lower.startsWith("android/obb/");
    }

    private static void mediaQuery(OutputStream out, String columns, String where) throws Exception {
        List<String> command = new ArrayList<>(Arrays.asList("/system/bin/content", "query", "--uri", MEDIA_URI,
            "--projection", columns));
        if (where != null) {
            command.add("--where");
            command.add(where);
        }
        Process process = new ProcessBuilder(command).redirectError(new File("/dev/null")).start();
        try (InputStream input = process.getInputStream()) {
            copy(input, out);
            if (process.waitFor() != 0 && where == null) throw new IOException("Media index unavailable");
        } finally { process.destroy(); }
    }

    private static void notifications(OutputStream out) throws Exception {
        String script = "cmd notification list 2>/dev/null | while IFS= read -r k; do [ -n \"$k\" ] || continue; " +
            "printf '\\000LLNTF:%s\\n' \"$k\"; cmd notification get \"$k\" 2>/dev/null; done";
        Process process = new ProcessBuilder("/system/bin/sh", "-c", script)
            .redirectError(new File("/dev/null")).start();
        try (InputStream input = process.getInputStream()) {
            copy(input, out);
            if (process.waitFor() != 0) throw new IOException("Notifications unavailable");
        } finally { process.destroy(); }
    }

    void receiveFile(String[] arguments, DataInputStream input) throws IOException {
        requireCount(arguments, 1);
        File target = sharedFile(arguments[0]);
        File parent = target.getParentFile();
        if (parent == null || !parent.isDirectory()) throw new IOException("Target directory unavailable");
        File stage = new File(parent, ".phone-upload-" + UUID.randomUUID().toString().replace("-", "") + ".tmp");
        boolean committed = false;
        try {
            byte[] buffer = new byte[65536];
            try (FileOutputStream out = new FileOutputStream(stage)) {
                while (true) {
                    int count = input.readInt();
                    if (count == 0) break;
                    if (count < 0 || count > buffer.length) throw new IOException("Invalid upload chunk");
                    input.readFully(buffer, 0, count);
                    out.write(buffer, 0, count);
                }
            }
            if (target.exists() && !target.delete()) throw new IOException("Cannot replace target file");
            if (!stage.renameTo(target)) throw new IOException("Cannot commit uploaded file");
            committed = true;
            target.setLastModified(System.currentTimeMillis());
            scanUploadedFile(target);
        } finally {
            if (!committed && stage.exists()) stage.delete();
        }
    }

    private static void scanUploadedFile(File target) {
        Process process = null;
        try {
            String uri = target.toURI().toASCIIString();
            process = new ProcessBuilder("/system/bin/am", "broadcast",
                "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", uri)
                .redirectOutput(new File("/dev/null"))
                .redirectError(new File("/dev/null"))
                .start();
            process.waitFor(3, TimeUnit.SECONDS);
        } catch (Exception ignored) {
        } finally {
            if (process != null) process.destroyForcibly();
        }
    }

    private static void text(OutputStream out, String content) throws IOException {
        out.write(content.getBytes(StandardCharsets.UTF_8));
    }

    private static void copy(InputStream input, OutputStream out) throws IOException {
        byte[] buffer = new byte[64 * 1024];
        for (int count; (count = input.read(buffer)) != -1;) out.write(buffer, 0, count);
    }
}
