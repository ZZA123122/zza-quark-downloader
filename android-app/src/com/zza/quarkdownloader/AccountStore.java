package com.zza.quarkdownloader;

import android.content.Context;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

public class AccountStore {
    public static class Account {
        public String id;
        public String nickname;
        public String cookie;
        public String status;
        public long created;
        public long lastCheck;
    }

    private final File file;

    public AccountStore(Context ctx) {
        this.file = new File(ctx.getFilesDir(), "accounts.json");
    }

    public synchronized List<Account> load() {
        List<Account> list = new ArrayList<>();
        if (!file.exists()) return list;
        try (FileInputStream fis = new FileInputStream(file)) {
            byte[] data = new byte[(int) file.length()];
            int off = 0;
            while (off < data.length) {
                int r = fis.read(data, off, data.length - off);
                if (r < 0) break;
                off += r;
            }
            String json = new String(data, 0, off, StandardCharsets.UTF_8);
            JSONArray arr = new JSONArray(json);
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.optJSONObject(i);
                if (o == null) continue;
                Account a = new Account();
                a.id = o.optString("id", UUID.randomUUID().toString().substring(0, 12));
                a.nickname = o.optString("nickname", "未知账号");
                a.cookie = o.optString("cookie", "");
                a.status = o.optString("status", "ok");
                a.created = o.optLong("created", 0);
                a.lastCheck = o.optLong("last_check", 0);
                list.add(a);
            }
        } catch (Exception ignored) {
        }
        return list;
    }

    public synchronized void save(List<Account> list) {
        try {
            JSONArray arr = new JSONArray();
            for (Account a : list) {
                JSONObject o = new JSONObject();
                o.put("id", a.id);
                o.put("nickname", a.nickname);
                o.put("cookie", a.cookie);
                o.put("status", a.status);
                o.put("created", a.created);
                o.put("last_check", a.lastCheck);
                arr.put(o);
            }
            File tmp = new File(file.getAbsolutePath() + ".tmp");
            try (FileOutputStream fos = new FileOutputStream(tmp)) {
                fos.write(arr.toString(2).getBytes(StandardCharsets.UTF_8));
            }
            if (!tmp.renameTo(file)) {
                file.delete();
                tmp.renameTo(file);
            }
        } catch (Exception ignored) {
        }
    }

    public synchronized String upsert(List<Account> list, String nickname, String cookie) {
        long now = System.currentTimeMillis() / 1000L;
        String uid = QuarkApi.cookieUid(cookie);
        String nick = (nickname == null || nickname.isEmpty()) ? "未知账号" : nickname;
        for (Account a : list) {
            if (!uid.isEmpty() && uid.equals(QuarkApi.cookieUid(a.cookie))) {
                a.nickname = nick;
                a.cookie = cookie;
                a.status = "ok";
                a.lastCheck = now;
                save(list);
                return "已更新（同一账号自动去重）";
            }
        }
        Account a = new Account();
        a.id = UUID.randomUUID().toString().replace("-", "").substring(0, 12);
        a.nickname = nick;
        a.cookie = cookie;
        a.status = "ok";
        a.created = now;
        a.lastCheck = now;
        list.add(a);
        save(list);
        return "已添加";
    }
}
