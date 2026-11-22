import lightsout.runtime.ProcessDeadline;
import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;

/**
 * Resident command loop for the panel tool.
 *
 * Starting the vendor bridges costs a fresh VM and a vendor client registration every time, and
 * this television's picture service stops answering once a handful of those clients have come and
 * gone. One long-lived process handles every command instead, which also takes a write from about
 * a second down to a few milliseconds. The host reaches it through an adb port forward.
 */
final class PanelDaemon {
    static final int Port = 39321;

    private PanelDaemon() { }

    static void serve(int port, String output) throws Exception {
        try (ServerSocket server = new ServerSocket(port, 4, InetAddress.getByName("127.0.0.1"))) {
            server.setSoTimeout(5 * 60 * 1000);
            PanelIo.write(output, "ready=1");
            while (true) {
                Socket socket;
                try { socket = server.accept(); }
                catch (SocketTimeoutException idle) { break; }
                try (Socket client = socket; ProcessDeadline deadline = ProcessDeadline.start(10)) {
                    client.setSoTimeout(5000);
                    BufferedReader reader = new BufferedReader(
                            new InputStreamReader(client.getInputStream(), StandardCharsets.UTF_8));
                    BufferedWriter writer = new BufferedWriter(
                            new OutputStreamWriter(client.getOutputStream(), StandardCharsets.UTF_8));
                    String line = readCommand(reader);
                    if (line == null) continue;
                    line = line.trim();
                    if ("stop".equals(line)) {
                        writer.write("stopped=1\n");
                        writer.flush();
                        break;
                    }
                    String reply;
                    try {
                        reply = line.isEmpty() ? "error=empty" : route(line.split(" "));
                    } catch (PictureTool.ReadTimeout timeout) {
                        try {
                            server.close();
                            writer.write(timeout.reply + " resident=stopped\n");
                            writer.flush();
                        } finally {
                            ProcessDeadline.killOwnProcess();
                        }
                        return;
                    }
                    writer.write(reply + "\n");
                    writer.flush();
                }
            }
        }
        PanelIo.finish(output, "stopped=1");
    }

    private static String readCommand(BufferedReader reader) throws java.io.IOException {
        StringBuilder command = new StringBuilder();
        while (command.length() <= 1024) {
            int character = reader.read();
            if (character == '\n') return command.toString();
            if (character < 0) break;
            command.append((char)character);
        }
        return null;
    }

    /** The first word names the entry class, the rest is that class's command. */
    private static String route(String[] words) throws PictureTool.ReadTimeout {
        if (words.length < 2) return "error=empty";
        String[] arguments = java.util.Arrays.copyOfRange(words, 1, words.length);
        if ("PictureTool".equals(words[0])) return PictureTool.execute(arguments);
        if ("HdrToneTool".equals(words[0])) return HdrToneTool.execute(arguments);
        if ("LightTool".equals(words[0])) return LightTool.execute(arguments);
        if ("SoundTool".equals(words[0])) return SoundTool.execute(arguments);
        return "error=unknown_entry";
    }
}
