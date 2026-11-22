import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;

/**
 * Result hand-off for the panel tools.
 *
 * Every one of these commands runs in a bare {@code app_process} VM that the vendor libraries
 * leave with non-daemon threads of their own, so returning from {@code main} does not end the
 * process. A few dozen idle copies of the tool then sit on the vendor services and new calls
 * start blocking. Writing the result and halting makes one call one short-lived process.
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
}
