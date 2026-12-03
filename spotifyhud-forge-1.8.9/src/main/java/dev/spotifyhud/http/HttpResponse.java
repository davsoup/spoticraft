package dev.spotifyhud.http;

import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Map;
import java.util.OptionalLong;
import java.util.Optional;

public final class HttpResponse<T> {
    private final int code;
    private final T body;
    private final Headers headers;

    HttpResponse(int code, T body, Headers headers) {
        this.code = code;
        this.body = body;
        this.headers = headers;
    }

    public int statusCode() {
        return code;
    }

    public T body() {
        return body;
    }

    public Headers headers() {
        return headers;
    }

    public interface BodyHandler<T> {
        T convert(byte[] data);
    }

    public static final class BodyHandlers {
        private BodyHandlers() {
        }

        public static BodyHandler<String> ofString() {
            return d -> new String(d, StandardCharsets.UTF_8);
        }

        public static BodyHandler<byte[]> ofByteArray() {
            return d -> d;
        }
    }

    public static final class Headers {
        private final Map<String, List<String>> map;

        Headers(Map<String, List<String>> m) {
            map = m;
        }

        public Optional<String> firstValue(String name) {
            for (Map.Entry<String, List<String>> e : map.entrySet()) {
                if (e.getKey() != null && e.getKey().equalsIgnoreCase(name) && !e.getValue().isEmpty()) {
                    return Optional.of(e.getValue().get(0));
                }
            }
            return Optional.empty();
        }

        public OptionalLong firstValueAsLong(String name) {
            Optional<String> v = firstValue(name);
            if (!v.isPresent()) return OptionalLong.empty();
            try {
                return OptionalLong.of(Long.parseLong(v.get().trim()));
            } catch (NumberFormatException e) {
                return OptionalLong.empty();
            }
        }
    }
}
