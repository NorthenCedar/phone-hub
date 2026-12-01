import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.OutputStream;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.CompletionService;
import java.util.concurrent.ExecutorCompletionService;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class PhoneThumbnails {
    private static final class Result {
        final int index;
        final long originalSize;
        final byte[] thumbnail;

        Result(int index, long originalSize, byte[] thumbnail) {
            this.index = index;
            this.originalSize = originalSize;
            this.thumbnail = thumbnail;
        }
    }

    private static final class Decoder {
        final Class<?> options = Class.forName("android.graphics.BitmapFactory$Options");
        final Class<?> bitmap = Class.forName("android.graphics.Bitmap");
        final Class<?> format = Class.forName("android.graphics.Bitmap$CompressFormat");
        final Method decode = Class.forName("android.graphics.BitmapFactory").getMethod("decodeFile", String.class, options);
        final Field boundsOnly = options.getField("inJustDecodeBounds");
        final Field sampleSize = options.getField("inSampleSize");
        final Field outWidth = options.getField("outWidth");
        final Field outHeight = options.getField("outHeight");
        final Method widthOf = bitmap.getMethod("getWidth");
        final Method heightOf = bitmap.getMethod("getHeight");
        final Method scaled = bitmap.getMethod("createScaledBitmap", bitmap, int.class, int.class, boolean.class);
        final Method encode = bitmap.getMethod("compress", format, int.class, java.io.OutputStream.class);
        final Method recycle = bitmap.getMethod("recycle");
        final Object jpeg = format.getField("JPEG").get(null);
        final Object png = format.getField("PNG").get(null);

        Decoder() throws ReflectiveOperationException {}

        byte[] read(File file) throws Exception {
            Object opts = options.getConstructor().newInstance();
            boundsOnly.setBoolean(opts, true);
            decode.invoke(null, file.getPath(), opts);
            int largestSide = Math.max(outWidth.getInt(opts), outHeight.getInt(opts));
            if (largestSide < 1) return new byte[0];

            int sample = 1;
            while (largestSide / sample > 512) sample *= 2;
            sampleSize.setInt(opts, sample);
            boundsOnly.setBoolean(opts, false);
            Object source = decode.invoke(null, file.getPath(), opts);
            if (source == null) return new byte[0];

            Object result = source;
            try {
                int width = (Integer) widthOf.invoke(source), height = (Integer) heightOf.invoke(source);
                double scale = Math.min(1.0, Math.min(240.0 / width, 180.0 / height));
                if (scale < 1.0) {
                    result = scaled.invoke(null, source, Math.max(1, (int) (width * scale)),
                            Math.max(1, (int) (height * scale)), true);
                }
                ByteArrayOutputStream bytes = new ByteArrayOutputStream();
                if (Boolean.TRUE.equals(encode.invoke(result, jpeg, 80, bytes)) && bytes.size() <= 96 * 1024) {
                    return bytes.toByteArray();
                }
                bytes.reset();
                if (Boolean.TRUE.equals(encode.invoke(result, png, 100, bytes)) && bytes.size() <= 96 * 1024) {
                    return bytes.toByteArray();
                }
                return new byte[0];
            } finally {
                if (result != source) recycle.invoke(result);
                recycle.invoke(source);
            }
        }
    }

    public static void main(String[] paths) throws Exception {
        write(paths, System.out);
    }

    static void write(String[] paths, OutputStream target) throws Exception {
        if (paths.length == 0 || paths.length > 40) {
            throw new IllegalArgumentException("Invalid thumbnail batch size");
        }
        String root = new File("/storage/emulated/0").getCanonicalPath() + File.separator;
        Decoder renderer = new Decoder();
        ExecutorService decoder = Executors.newFixedThreadPool(2);
        try {
            CompletionService<Result> pending = new ExecutorCompletionService<>(decoder);
            for (int index = 0; index < paths.length; index++) {
                final int position = index;
                pending.submit(() -> thumbnail(position, paths[position], root, renderer));
            }
            BufferedOutputStream out = new BufferedOutputStream(target);
            for (int index = 0; index < paths.length; index++) {
                Result result = pending.take().get();
                out.write((result.index + "\0" + result.thumbnail.length + "\0" + result.originalSize + "\0")
                    .getBytes(StandardCharsets.US_ASCII));
                out.write(result.thumbnail);
                out.flush();
            }
        } finally {
            decoder.shutdownNow();
        }
    }

    private static Result thumbnail(int index, String path, String root, Decoder renderer) {
        long originalSize = 0;
        try {
            File photo = new File(path).getCanonicalFile();
            if (!photo.getPath().startsWith(root) || !photo.isFile()) {
                return new Result(index, 0, new byte[0]);
            }
            String relative = photo.getPath().substring(root.length()).toLowerCase(Locale.ROOT);
            if (relative.startsWith("android/data/") || relative.startsWith("android/obb/")) {
                return new Result(index, 0, new byte[0]);
            }
            originalSize = photo.length();
            return new Result(index, originalSize, renderer.read(photo));
        } catch (Exception error) {
            // A missing file or unsupported format leaves its desktop placeholder in place.
            Throwable cause = error.getCause();
            System.err.println("PhoneThumbnails: " + (cause == null ? error : cause).getClass().getSimpleName());
        }
        return new Result(index, originalSize, new byte[0]);
    }
}
