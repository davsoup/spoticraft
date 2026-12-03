package dev.spotifyhud.http;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.time.Duration;
import java.util.List;
import java.util.Map;

/** Tiny stand-in for java.net.http.HttpClient on Java 8 (HttpURLConnection underneath). */
public final class HttpClient {
    private final int connectMs;

    private HttpClient(int connectMs) {
        this.connectMs = connectMs;
    }

    public static Builder newBuilder() {
        return new Builder();
    }

    public static final class Builder {
        private int ms = 8000;

        public Builder connectTimeout(Duration d) {
            ms = (int) d.toMillis();
            return this;
        }

        public HttpClient build() {
            return new HttpClient(ms);
        }
    }

    public <T> HttpResponse<T> send(HttpRequest req, HttpResponse.BodyHandler<T> handler) throws IOException, InterruptedException {
        HttpURLConnection c = (HttpURLConnection) req.uri.toURL().openConnection();
        c.setConnectTimeout(connectMs);
        c.setReadTimeout(req.timeoutMs);
        c.setInstanceFollowRedirects(true);
        c.setRequestMethod(req.method);
        for (Map.Entry<String, String> h : req.headers.entrySet()) c.setRequestProperty(h.getKey(), h.getValue());
        if (req.body != null && !(req.method.equals("GET"))) {
            c.setDoOutput(true);
            byte[] b = req.body;
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) {
                o.write(b);
            }
        }
        int code = c.getResponseCode();
        InputStream in = code >= 400 ? c.getErrorStream() : c.getInputStream();
        byte[] data = new byte[0];
        if (in != null) {
            try (InputStream i = in) {
                ByteArrayOutputStream bo = new ByteArrayOutputStream();
                byte[] buf = new byte[8192];
                int n;
                while ((n = i.read(buf)) > 0) bo.write(buf, 0, n);
                data = bo.toByteArray();
            }
        }
        Map<String, List<String>> hs = c.getHeaderFields();
        c.disconnect();
        return new HttpResponse<T>(code, handler.convert(data), new HttpResponse.Headers(hs));
    }
}
