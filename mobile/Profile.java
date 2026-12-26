package app.j0vpn;

import java.net.IDN;
import java.net.URI;
import java.net.URLDecoder;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Base64;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.regex.Pattern;
import org.json.JSONArray;
import org.json.JSONObject;

/** Local profile parsing only. The caller resolves the endpoint before building a session. */
final class Profile {
    final String name, host, protocol, transport, security, link;
    final int port;
    private final String secret, method;
    private final Map<String,String> params = new HashMap<>();
    private static final int MAX_BYTES = 2_000_000;
    private static final Pattern CONTROL = Pattern.compile("[\\p{Cc}\\ufffd]");
    private static final Pattern PRIVATE_LABEL =
        Pattern.compile("(?i)\\b(password|pass|token|key|auth|uuid|pbk|sid)\\s*=");

    // Parser exceptions (including URI and Base64 errors) may include their input.
    private static IllegalArgumentException invalid() {
        return new IllegalArgumentException("Invalid or unsupported proxy profile");
    }

    private static void require(boolean valid) {
        if (!valid) throw invalid();
    }

    private static String lower(String s) { return s.toLowerCase(Locale.ROOT); }
    private static boolean oneOf(String value, String... allowed) {
        return Arrays.asList(allowed).contains(value);
    }

    private static String decode(String s) throws Exception {
        // A URI plus is literal, including in base64 keys and HTTP paths.
        return URLDecoder.decode(s.replace("+", "%2B"), "UTF-8");
    }

    private static String from64(String data) throws Exception {
        byte[] raw = Base64.getDecoder().decode(data.replace('-', '+').replace('_', '/'));
        return StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(raw)).toString();
    }

    private static String hostname(String input) throws Exception {
        require(input != null && !input.isEmpty() && input.length() <= 254 &&
                !input.contains("%") && !CONTROL.matcher(input).find());
        if (input.indexOf(':') >= 0) {
            String literal = input.startsWith("[") ? input : "[" + input + "]";
            URI ip = new URI("https://" + literal + "/").parseServerAuthority();
            require(literal.equals(ip.getHost()) && ip.getPort() == -1);
            return literal.substring(1, literal.length()-1);
        }
        String ascii = IDN.toASCII(input, IDN.USE_STD3_ASCII_RULES);
        require(ascii.length() <= 254 && !ascii.isEmpty() && !ascii.equals("."));
        return lower(ascii);
    }

    private String q(String key, String fallback) {
        String value = params.get(key);
        return value == null || value.isEmpty() ? fallback : value;
    }
    private String q(String key) { return q(key, ""); }

    private void readOptions(String query) throws Exception {
        if (query == null || query.isEmpty()) return;
        for (String pair : query.split("&")) {
            if (pair.isEmpty()) continue;
            int at = pair.indexOf('=');
            require(at > 0 && at <= 64 && params.size() < 64);
            String key = lower(decode(pair.substring(0,at)));
            String value = decode(pair.substring(at+1));
            require(!params.containsKey(key) && !CONTROL.matcher(key).find() && !CONTROL.matcher(value).find());
            if (oneOf(key,"insecure","allowinsecure")) require(oneOf(lower(value),"false","0"));
            if (oneOf(key,"peer","sni") && !value.isEmpty()) value = hostname(value);
            params.put(key,value);
        }
    }

    private void only(String... allowed) {
        require(Arrays.asList(allowed).containsAll(params.keySet()));
    }

    private static boolean contains(String label, String credential) {
        return !credential.isEmpty() && lower(label).contains(lower(credential));
    }

    private boolean sensitive(String label, String user) {
        if (label.contains("://") || PRIVATE_LABEL.matcher(label).find() || contains(label,secret) ||
            contains(label,user) || contains(label,q("pbk")) || contains(label,q("pqv")) ||
            (q("sid").length() >= 6 && contains(label,q("sid")))) return true;
        int split = secret.indexOf(':');
        return protocol.equals("hysteria2") && split >= 0 && contains(label,secret.substring(split+1));
    }

    private String label(String raw, String user) {
        try {
            String value = decode(raw == null ? "" : raw)
                .replaceAll("[\\p{Cc}\\p{Cf}\\p{Zl}\\p{Zp}\\ufffd]", "").trim();
            if (!value.isEmpty() && value.length() <= 95 && !sensitive(value,user) &&
                    !sensitive(decode(value),user)) return value;
        } catch (Exception ignored) { /* Fall back to the public endpoint. */ }
        return sensitive(host,user) ? protocol.toUpperCase(Locale.ROOT) : host;
    }

    Profile(String raw) throws Exception {
        try {
            require(raw != null && raw.length() <= 16000 && !CONTROL.matcher(raw).find());
            link = raw.trim();
            URI uri = new URI(link.replace(" ", "%20"));
            String scheme = lower(uri.getScheme());
            require(oneOf(scheme,"vless","trojan","ss","hysteria2","hy2") &&
                    oneOf(uri.getRawPath(),"","/"));
            protocol = scheme.equals("ss") ? "shadowsocks" : scheme.equals("hy2") ? "hysteria2" : scheme;
            String authority = uri.getRawAuthority();
            int at = authority.indexOf('@');
            require(at > 0 && at == authority.lastIndexOf('@'));
            String user = authority.substring(0,at);
            String endpoint = authority.substring(at+1);
            int separator = endpoint.lastIndexOf(':');
            boolean explicit = separator > endpoint.lastIndexOf(']');
            if (explicit) {
                String digits = endpoint.substring(separator+1);
                require(digits.matches("[0-9]{1,5}"));
                port = Integer.parseInt(digits);
                endpoint = endpoint.substring(0,separator);
            } else {
                require(protocol.equals("hysteria2"));
                port = 443;
            }
            require(port >= 1 && port <= 65535 && (!endpoint.contains(":") || endpoint.startsWith("[")));
            host = hostname(endpoint);
            readOptions(uri.getRawQuery());
            String id = decode(user), cipher = "";
            require(!id.trim().isEmpty() && !CONTROL.matcher(id).find());
            if (protocol.equals("shadowsocks")) {
                require(params.isEmpty());
                boolean encoded = !id.contains(":");
                if (encoded) {
                    require(id.matches("[A-Za-z0-9_-]+={0,2}"));
                    id = from64(id);
                }
                int sep = id.indexOf(':');
                require(sep > 0 && !CONTROL.matcher(id).find());
                cipher = lower(id.substring(0,sep));
                id = id.substring(sep+1);
                require(!id.trim().isEmpty());
                if (oneOf(cipher,"2022-blake3-aes-128-gcm","2022-blake3-aes-256-gcm","2022-blake3-chacha20-poly1305")) {
                    int size = cipher.contains("128") ? 16 : 32;
                    require(!encoded && Base64.getDecoder().decode(id).length == size);
                    require(Base64.getEncoder().encodeToString(Base64.getDecoder().decode(id)).equals(id));
                    security = "aead-2022";
                } else {
                    require(oneOf(cipher,"aes-128-gcm","aes-256-gcm","chacha20-poly1305","chacha20-ietf-poly1305",
                                  "xchacha20-poly1305","xchacha20-ietf-poly1305"));
                    security = "aead";
                }
                transport = "tcp+udp";
            } else if (protocol.equals("hysteria2")) {
                only("sni","security","insecure","allowinsecure","alpn","type");
                require(q("security","tls").equalsIgnoreCase("tls") && q("alpn","h3").equals("h3") &&
                        oneOf(lower(q("type","quic")),"quic","hysteria","hysteria2"));
                transport = "quic";
                security = "tls";
            } else {
                if (protocol.equals("vless")) {
                    only("security","sni","alpn","fp","type","host","path","servicename","authority","mode",
                         "headertype","allowinsecure","insecure","encryption","flow","pbk","sid","spx","pqv");
                    if (id.matches("[A-Fa-f0-9]{32}"))
                        id = id.replaceFirst("(.{8})(.{4})(.{4})(.{4})(.{12})","$1-$2-$3-$4-$5");
                    if (id.matches("(?i)[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}"))
                        id = UUID.fromString(id).toString();
                    else require(id.getBytes(StandardCharsets.UTF_8).length <= 30);
                } else {
                    only("security","sni","peer","alpn","fp","type","host","path","servicename","authority","mode",
                         "headertype","allowinsecure","insecure");
                    require(q("peer").isEmpty() || q("sni").isEmpty() || q("peer").equals(q("sni")));
                }
                String network = lower(q("type","tcp"));
                transport = network.equals("raw") ? "tcp" : network.equals("splithttp") ? "xhttp" : network;
                security = lower(q("security",protocol.equals("trojan") ? "tls" : "none"));
                require(oneOf(transport,"tcp","ws","grpc","httpupgrade","xhttp") && q("headertype","none").equals("none"));
                if (security.equals("reality")) {
                    require(protocol.equals("vless") && !q("sni").isEmpty() &&
                            q("pbk").matches("[A-Za-z0-9_-]{43}") && q("sid").matches("(?:[A-Fa-f0-9]{2}){0,8}"));
                } else require(security.equals("tls"));
            }
            method = cipher;
            secret = id;
            name = label(uri.getRawFragment(),user);
        } catch (Exception ignored) { throw invalid(); }
    }

    static List<Profile> parse(String text, int[] skipped) throws Exception {
        if (skipped != null && skipped.length > 0) skipped[0] = 0;
        try {
            require(text != null && text.length() <= MAX_BYTES && text.getBytes(StandardCharsets.UTF_8).length <= MAX_BYTES);
            text = text.trim();
            if (text.startsWith("\ufeff")) text = text.substring(1);
            if (!text.contains("://")) text = from64(text.replaceAll("\\s",""));
            if (text.startsWith("\ufeff")) text = text.substring(1);
            int breaks = 0;
            for (int i=0; i<text.length(); i++) {
                char c = text.charAt(i);
                if (c=='\n' || c=='\r') require(++breaks <= 10000);
            }
            Set<String> seen = new HashSet<>();
            List<Profile> result = new ArrayList<>();
            for (String line : text.split("[\\r\\n]")) {
                line = line.trim();
                if (!line.contains("://") || !seen.add(line)) continue;
                try { result.add(new Profile(line)); }
                catch (Exception ignored) {
                    if (skipped != null && skipped.length > 0) skipped[0]++;
                }
                require(result.size() <= 500);
            }
            require(!result.isEmpty());
            return result;
        } catch (Exception ignored) { throw invalid(); }
    }

    boolean canFragment() {
        if (!oneOf(protocol,"vless","trojan")) return false;
        if (!q("encryption","none").equals("none")) return false;
        if (!q("flow").isEmpty() && !(transport.equals("tcp") && q("flow").equals("xtls-rprx-vision"))) return false;
        if (security.equals("reality")) return transport.equals("tcp") && q("pqv").isEmpty();
        if (!q("alpn").isEmpty())
            for (String value : q("alpn").split(",",-1)) if (!oneOf(value,"h2","http/1.1")) return false;
        return !transport.equals("xhttp") || q("mode","auto").equals("auto");
    }

    private static JSONObject obj(Object... pairs) throws Exception {
        JSONObject result = new JSONObject();
        for (int i=0;i<pairs.length;i+=2) result.put((String)pairs[i],pairs[i+1]);
        return result;
    }

    private static JSONArray arr(Object... values) {
        JSONArray result = new JSONArray();
        for (Object value : values) result.put(value);
        return result;
    }

    JSONObject outbound(String address, int fragment) throws Exception {
        try {
            require(fragment >= 0 && fragment <= 2 && (fragment == 0 || canFragment()));
            address = hostname(address);
            if (protocol.equals("shadowsocks"))
                return obj("protocol","shadowsocks","settings",obj("address",address,"port",port,"method",method,"password",secret));
            String sni = q("sni",q("peer",host));
            JSONObject tls = obj("serverName",sni);
            if (protocol.equals("hysteria2")) {
                tls.put("alpn",arr("h3"));
                return obj("protocol","hysteria","settings",obj("version",2,"address",address,"port",port),
                    "streamSettings",obj("network","hysteria","security","tls","tlsSettings",tls,
                                         "hysteriaSettings",obj("version",2,"auth",secret)));
            }
            JSONObject stream = obj("network",transport,"security",security);
            if (security.equals("reality")) {
                tls.put("fingerprint",q("fp","chrome")).put("publicKey",q("pbk")).put("shortId",q("sid")).put("spiderX",q("spx","/"));
                if (!q("pqv").isEmpty()) tls.put("mldsa65Verify",q("pqv"));
            } else {
                if (!q("fp").isEmpty()) tls.put("fingerprint",q("fp"));
                if (!q("alpn").isEmpty()) tls.put("alpn",arr((Object[])q("alpn").split(",",-1)));
            }
            stream.put(security+"Settings",tls);
            if (transport.equals("grpc")) {
                stream.put("grpcSettings",obj("serviceName",q("servicename"),"authority",q("authority"),"multiMode",q("mode").equals("multi")));
            } else if (oneOf(transport,"ws","httpupgrade","xhttp")) {
                JSONObject options = obj("path",q("path","/"),"host",q("host",sni));
                if (transport.equals("xhttp")) options.put("mode",q("mode","auto"));
                stream.put(transport+"Settings",options);
            }
            if (fragment != 0) {
                JSONObject settings = obj("packets","tlshello","lengths",arr(fragment==1?"128":"64"),
                    "delays",arr("0"),"maxSplit",fragment==1?"2":"4");
                stream.put("finalmask",obj("tcp",arr(obj("type","fragment","settings",settings))));
            }
            if (protocol.equals("trojan"))
                return obj("protocol","trojan","settings",obj("address",address,"port",port,"password",secret),"streamSettings",stream);
            JSONObject user = obj("id",secret,"encryption",q("encryption","none"));
            if (!q("flow").isEmpty()) user.put("flow",q("flow"));
            JSONObject node = obj("address",address,"port",port,"users",arr(user));
            return obj("protocol","vless","settings",obj("vnext",arr(node)),"streamSettings",stream);
        } catch (Exception ignored) { throw invalid(); }
    }
}
