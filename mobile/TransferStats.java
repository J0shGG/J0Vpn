package app.j0vpn;

import java.util.Locale;

/** Monotonic per-session sampling of this application's UID network counters. */
final class TransferStats {
    static final class Meter {
        private long rx=-1,tx=-1,at;

        synchronized void reset(){rx=tx=-1;at=0;}

        synchronized long[] sample(long totalRx,long totalTx,long now){
            if(totalRx<0 || totalTx<0 || now<=0){reset();return new long[]{0,0};}
            if(at==0 || now<=at || totalRx<rx || totalTx<tx){
                rx=totalRx;tx=totalTx;at=now;
                return new long[]{0,0};
            }
            long elapsed=now-at;
            long[] rate={rate(totalRx-rx,elapsed),rate(totalTx-tx,elapsed)};
            rx=totalRx;tx=totalTx;at=now;
            return rate;
        }

        private static long rate(long delta,long elapsed){
            if(delta<=0)return 0;
            if(delta>Long.MAX_VALUE/1000)return Long.MAX_VALUE;
            return delta*1000/elapsed;
        }
    }

    static String rate(long bytes,boolean english){
        final String[] en={"B/s","KB/s","MB/s","GB/s","TB/s"};
        final String[] ru={"Б/с","КБ/с","МБ/с","ГБ/с","ТБ/с"};
        double value=Math.max(0,bytes);
        int unit=0;
        while(value>=1000 && unit<en.length-1){value/=1000;unit++;}
        String number=String.format(Locale.ROOT,unit==0 || value>=10?"%.0f":"%.1f",value);
        if(!english)number=number.replace('.',',');
        return number+" "+(english?en:ru)[unit];
    }

    static String label(long rx,long tx,boolean english){
        return "RX ↓ "+rate(rx,english)+"  ·  TX ↑ "+rate(tx,english);
    }
}
