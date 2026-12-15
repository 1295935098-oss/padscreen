package com.padscreen.usbfixture;

import android.app.Instrumentation;
import android.graphics.Bitmap;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Base64;
import android.util.Log;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;

/**
 * Local-only test peer in the ephemeral emulator. It has no activity, obtains no
 * screen contents and does not connect to the Internet. Not part of the release.
 */
public final class Peer extends Instrumentation {
    private static final String TAG = "PadUsbFixture";
    private String address;
    private byte[] jpeg;

    @Override public void onCreate(Bundle args) {
        super.onCreate(args);
        boolean second = "2".equals(args.getString("round"));
        address = second ? "192.168.202.6" : "192.168.202.2";
        Bitmap picture = Bitmap.createBitmap(800,480,Bitmap.Config.ARGB_8888);
        picture.eraseColor(second ? 0xff00a884 : 0xff156fd4);
        ByteArrayOutputStream buf = new ByteArrayOutputStream();
        picture.compress(Bitmap.CompressFormat.JPEG, 93, buf);
        jpeg = buf.toByteArray();
        picture.recycle();
        start();
    }

    @Override public void onStart() {
        long end = SystemClock.elapsedRealtime()+180000L;
        try (ServerSocket listener = new ServerSocket(8765,4,InetAddress.getByName(address))) {
            listener.setSoTimeout(1200);
            Log.i(TAG, "READY "+address);
            while (SystemClock.elapsedRealtime()<end) {
                try {
                    Socket s = listener.accept();
                    new Thread(() -> serve(s)).start();
                } catch (SocketTimeoutException ignored) { }
            }
        } catch (Exception e) { Log.e(TAG, "fixture failed", e); }
        finish(0, new Bundle());
    }

    private static byte[] bytes(String s) {
        return s.getBytes(StandardCharsets.UTF_8);
    }

    private static String line(DataInputStream in) throws IOException {
        StringBuilder data = new StringBuilder();
        while (data.length()<2048) {
            int b = in.readUnsignedByte();
            if (b=='\n') return data.toString();
            if (b!='\r') data.append((char)b);
        }
        throw new IOException("Header too large");
    }

    private static void frame(DataOutputStream out,int code,byte[] data) throws IOException {
        out.writeByte(128|code);
        if (data.length<126) out.writeByte(data.length);
        else if (data.length<65536) {out.writeByte(126);out.writeShort(data.length);}
        else throw new IOException("Frame too large");
        out.write(data);
        out.flush();
    }

    private void serve(Socket s) {
        try (Socket socket=s) {
            if (!"192.168.202.1".equals(socket.getInetAddress().getHostAddress())) return;
            socket.setSoTimeout(3000);
            DataInputStream in=new DataInputStream(socket.getInputStream());
            DataOutputStream out=new DataOutputStream(socket.getOutputStream());
            String request=line(in);
            String wsKey=null;
            for(int count=0;count<40;count++){
                String field=line(in);
                if(field.isEmpty()) break;
                if(field.regionMatches(true,0,"Sec-WebSocket-Key:",0,18)) wsKey=field.substring(18).trim();
            }
            if(request.equals("GET /api/info HTTP/1.1")) {
                byte[] json=bytes("{\"app\":\"PadScreen\",\"version\":\"1.0.10\",\"protocol\":1,"+
                    "\"server\":{\"platform\":\"windows\",\"port\":8765},"+
                    "\"codec\":\"jpeg\",\"auth\":\"pin\",\"endpoints\":{\"websocket\":\"/ws\"}}");
                out.write(bytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "+
                            json.length+"\r\nConnection: close\r\n\r\n"));
                out.write(json);
                out.flush();
                Log.i(TAG,"INFO "+address);
                return;
            }
            if(!request.startsWith("GET /ws?pin=4729&client=android&") || wsKey==null) return;
            String key=Base64.encodeToString(MessageDigest.getInstance("SHA-1")
                    .digest(bytes(wsKey+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")),Base64.NO_WRAP);
            out.write(bytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n"+
                            "Connection: Upgrade\r\nSec-WebSocket-Accept: "+key+"\r\n\r\n"));
            frame(out,1,bytes("{\"t\":\"hello\",\"name\":\"USB test PC\",\"platform\":\"windows\","+
                        "\"codec\":\"jpeg\",\"proto\":1,\"w\":800,\"h\":480,\"transport\":\"wired\","+
                        "\"settings\":{\"fps\":60,\"maxw\":1920,\"quality\":72,\"mode\":\"mirror\"}}"));
            Log.i(TAG,"PAIRED "+address);
            for(int i=0;i<400;i++) {
                frame(out,2,jpeg);
                Thread.sleep(165);
                if(in.available()<2) continue;
                int opcode=in.readUnsignedByte() & 15;
                int flags=in.readUnsignedByte();
                int length=flags&127;
                if(length==126) length=in.readUnsignedShort();
                else if(length==127) return;
                if(length>8192) return;
                byte[] mask=new byte[4];
                if((flags&128)!=0) in.readFully(mask);
                byte[] payload=new byte[length];
                in.readFully(payload);
                for(int p=0;p<length;p++)payload[p]^=mask[p%4];
                if(opcode==9) frame(out,10,payload);
                if(opcode==8)return;
            }
        } catch(Exception e) {
            if(!(e instanceof IOException)) Log.e(TAG,"test session failure",e);
        }
    }
}
