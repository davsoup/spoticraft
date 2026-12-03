package dev.spotifyhud.http;

import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.Map;

public final class HttpRequest {
    final URI uri;
    final String method;
    final Map<String, String> headers;
    final byte[] body;
    final int timeoutMs;

    private HttpRequest(Builder b) {
        uri = b.uri;
        method = b.method;
        headers = b.headers;
        body = b.body;
        timeoutMs = b.timeoutMs;
    }

    public static Builder newBuilder(URI uri) {
        Builder b = new Builder();
        b.uri = uri;
        return b;
    }

    public static Builder newBuilder() {
        return new Builder();
    }

    public static final class BodyPublisher {
        final byte[] data;

        BodyPublisher(byte[] d) {
            data = d;
        }
    }

    public static final class BodyPublishers {
        private BodyPublishers() {
        }

        public static BodyPublisher ofString(String s) {
            return new BodyPublisher(s.getBytes(StandardCharsets.UTF_8));
        }

        public static BodyPublisher noBody() {
            return new BodyPublisher(new byte[0]);
        }
    }

    public static final class Builder {
        URI uri;
        String method = "GET";
        final Map<String, String> headers = new LinkedHashMap<>();
        byte[] body;
        int timeoutMs = 10000;

        public Builder uri(URI u) {
            uri = u;
            return this;
        }

        public Builder timeout(Duration d) {
            timeoutMs = (int) d.toMillis();
            return this;
        }

        public Builder header(String k, String v) {
            headers.put(k, v);
            return this;
        }

        public Builder GET() {
            method = "GET";
            body = null;
            return this;
        }

        public Builder POST(BodyPublisher p) {
            return method("POST", p);
        }

        public Builder method(String m, BodyPublisher p) {
            method = m;
            body = p.data;
            return this;
        }

        public HttpRequest build() {
            return new HttpRequest(this);
        }
    }
}
