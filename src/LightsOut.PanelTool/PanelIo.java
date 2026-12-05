import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;

/**
 * Shared plumbing for the panel tools.
 *
 * Every one of these commands runs in a bare {@code app_process} VM that the vendor libraries
 * leave with non-daemon threads of their own, so returning from {@code main} does not end the
 * process. A few dozen idle copies of the tool then sit on the vendor services and new calls
 * start blocking. Writing the result and halting makes one call one short-lived process.
 *
 * The argument and error helpers live here too: every tool parses the same command line and
 * reports the same one-line failure, and a second copy of either is where the off-by-one that
 * used to drop the light strip's colour argument came from.
 */
final class PanelIo {
    private PanelIo() { }

    static void finish(String path, String text) {
        write(path, text);
        Runtime.getRuntime().halt(0);
    }

    static void write(String path, String text) {
        File file = new File(path);
        File parent = file.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        try (BufferedWriter writer = new BufferedWriter(
                new OutputStreamWriter(new FileOutputStream(file), StandardCharsets.UTF_8))) {
            writer.write(text);
            writer.flush();
        } catch (Exception ignored) {
            // The caller reports a missing result.
        }
    }

    /**
     * The argument at {@code index}, or {@code fallback} when the command line does not carry one.
     *
     * The command never includes the result file: {@code main} strips it before calling
     * {@code execute}, and the resident daemon never had it. So the bound is the array length,
     * not the length minus one.
     */
    static int number(String[] args, int index, int fallback) {
        if (index >= args.length) return fallback;
        try { return Integer.parseInt(args[index]); } catch (NumberFormatException invalid) { return fallback; }
    }

    static int clamp(int value, int low, int high) {
        return Math.max(low, Math.min(high, value));
    }

    /** The innermost cause, as one line, for the {@code error=} field. */
    static String describe(Throwable failure) {
        Throwable cause = failure.getCause() == null ? failure : failure.getCause();
        String message = cause.getMessage();
        return cause.getClass().getSimpleName() + (message == null ? "" : ":" + message.replace('\n', ' '));
    }
}
