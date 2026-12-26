package app.j0vpn;

import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.os.Build;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

/** Resource-free native controls shared by the main screen and its dialogs. */
final class PhoneUi {
    static final int PAPER=0xff111111, CARD=0xff1c1c1c, LINE=0xff363636, FIELD=0xff292929;
    static final int WHITE=0xfff4f4f4, GRAY=0xffbdbdbd;
    static final int MATCH=-1, WRAP=-2;
    final Activity a;
    PhoneUi(Activity activity){a=activity;}
    int dp(int size){return Math.round(size*a.getResources().getDisplayMetrics().density);}

    GradientDrawable rounded(int color,int radius,boolean border){
        GradientDrawable g=new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(dp(radius));
        if(border)g.setStroke(Math.max(1,dp(1)),LINE);
        return g;
    }
    void touch(View v,int color,int radius){
        v.setClickable(true);
        v.setFocusable(true);
        v.setFilterTouchesWhenObscured(true);
        v.setBackground(new RippleDrawable(ColorStateList.valueOf(color==WHITE?0x35000000:0x45ffffff),
                rounded(color,radius,false),rounded(WHITE,radius,false)));
    }
    LinearLayout box(boolean horizontal){
        LinearLayout l=new LinearLayout(a);
        l.setOrientation(horizontal?LinearLayout.HORIZONTAL:LinearLayout.VERTICAL);
        if(horizontal)l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }
    <T extends View> T add(LinearLayout parent,T child,int top){
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(MATCH,WRAP);
        lp.topMargin=dp(top);
        parent.addView(child,lp);
        return child;
    }
    void flex(LinearLayout row,View v,int gap){
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(0,WRAP,1);
        lp.setMarginStart(dp(gap));
        row.addView(v,lp);
    }
    LinearLayout panel(LinearLayout parent){
        LinearLayout b=add(parent,box(false),14);
        b.setBackground(rounded(CARD,20,true));
        b.setPadding(dp(16),dp(15),dp(16),dp(16));
        return b;
    }
    TextView text(String value,int sp,int color,boolean bold){
        TextView t=new TextView(a);
        t.setText(value);
        t.setTextColor(color);
        t.setTextSize(sp);
        t.setTypeface(Typeface.create(bold?"sans-serif-medium":"sans-serif",Typeface.NORMAL));
        t.setIncludeFontPadding(false);
        t.setLineSpacing(dp(2),1);
        return t;
    }
    TextView heading(String value){
        TextView t=text(value,20,WHITE,true);
        t.setAccessibilityHeading(true);
        return t;
    }
    Button button(String value,boolean light,Runnable action){
        Button b=new Button(a);
        b.setAllCaps(false);
        b.setText(value);
        b.setTextSize(15);
        b.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        b.setLetterSpacing(0);
        b.setMinWidth(0);
        b.setMinimumWidth(dp(48));
        b.setMinHeight(dp(48));
        b.setMinimumHeight(dp(48));
        b.setBackgroundTintList(null);
        b.setStateListAnimator(null);
        b.setElevation(0);
        b.setPadding(dp(12),dp(9),dp(12),dp(9));
        b.setGravity(Gravity.CENTER);
        b.setTextColor(light?PAPER:WHITE);
        touch(b,light?WHITE:FIELD,12);
        b.setOnClickListener(v->action.run());
        return b;
    }
    void enable(View v,boolean yes){
        v.setEnabled(yes);
        v.setAlpha(yes?1:.48f);
    }
    void line(LinearLayout box){
        View v=new View(a); v.setBackgroundColor(LINE);
        box.addView(v,MATCH,Math.max(1,dp(1)));
    }
    // A compact two-line setting remains legible at large system font sizes.
    final class Setting extends LinearLayout {
        final TextView label,value;
        Setting(String title,Runnable action){
            super(a);
            setOrientation(HORIZONTAL);setGravity(Gravity.CENTER_VERTICAL);
            setMinimumHeight(dp(64));
            setPadding(dp(4),dp(9),dp(4),dp(9));
            touch(this,Color.TRANSPARENT,8);
            LinearLayout words=box(false);
            label=add(words,text(title,13,GRAY,false),0);
            value=add(words,text("",16,WHITE,true),3);
            value.setMaxLines(2);value.setEllipsize(TextUtils.TruncateAt.END);
            flex(this,words,0);
            TextView arrow=text("›",24,GRAY,false);
            arrow.setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
            arrow.setPadding(dp(10),0,dp(4),0);
            addView(arrow);
            setOnClickListener(v->action.run());
        }
        void show(String summary){
            if(TextUtils.equals(value.getText(),summary))return;
            value.setText(summary);
            setContentDescription(label.getText()+", "+summary);
        }
        @Override public CharSequence getAccessibilityClassName(){return Button.class.getName();}
    }

    void install(ScrollView scroll){
        Window w=a.getWindow();
        w.setBackgroundDrawable(new ColorDrawable(PAPER));
        w.addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        w.setStatusBarColor(PAPER);
        w.setNavigationBarColor(PAPER);
        w.getDecorView().setSystemUiVisibility(0);
        FrameLayout root=new FrameLayout(a);
        root.setBackgroundColor(PAPER);
        root.addView(scroll,new FrameLayout.LayoutParams(MATCH,MATCH));
        if(Build.VERSION.SDK_INT>=30){
            w.setDecorFitsSystemWindows(false);
            root.setOnApplyWindowInsetsListener((v,insets)->{
                android.graphics.Insets safe=insets.getInsets(WindowInsets.Type.systemBars()|
                        WindowInsets.Type.displayCutout()|WindowInsets.Type.ime());
                v.setPadding(safe.left,safe.top,safe.right,safe.bottom);
                return insets;
            });
        }
        a.setContentView(root);
        if(Build.VERSION.SDK_INT>=30 && w.getInsetsController()!=null){
            w.getInsetsController().setSystemBarsAppearance(0,WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS|
                    WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS);
        }
        root.requestApplyInsets();
    }

    // Floating windows keep platform cutout avoidance. The scroll area yields to the IME,
    // leaving the action buttons reachable even when the keyboard is open.
    final class Sheet {
        final Dialog dialog=new Dialog(a,android.R.style.Theme_Material_Dialog);
        final LinearLayout outer=box(false), body=box(false), footer=box(true);
        final ScrollView scroller=new ScrollView(a);
        Sheet(String title){
            dialog.requestWindowFeature(Window.FEATURE_NO_TITLE);
            dialog.setTitle(title);
            Window w=dialog.getWindow();
            w.addFlags(WindowManager.LayoutParams.FLAG_SECURE);
            w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.setDimAmount(.75f);
            outer.setBackground(rounded(CARD,20,true));
            outer.setPadding(dp(18),dp(17),dp(18),dp(16));
            add(outer,heading(title),0);
            scroller.addView(body,new FrameLayout.LayoutParams(MATCH,WRAP));
            outer.addView(scroller,new LinearLayout.LayoutParams(MATCH,WRAP,1));
            add(outer,footer,12);
            dialog.setContentView(outer);
        }
        void action(String label,boolean light,Runnable run){
            flex(footer,button(label,light,run),footer.getChildCount()==0?0:8);
        }
        void show(){
            dialog.show();
            dialog.getWindow().setLayout(Math.min(dp(490),a.getResources().getDisplayMetrics().widthPixels-dp(28)),WRAP);
        }
        void close(){dialog.dismiss();}
    }

    static final class Brand extends View {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        Brand(Context context){super(context);setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);}
        @Override protected void onDraw(Canvas c){
            c.save();c.scale(getWidth()/36f,getHeight()/36f);
            p.setStyle(Paint.Style.FILL);p.setColor(WHITE);
            c.drawRoundRect(0,0,36,36,10,10,p);
            p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(4);p.setColor(PAPER);
            c.drawLine(11,10,25,10,p);c.drawLine(23,10,23,20,p);
            c.drawArc(11,14,23,26,0,180,false,p);
            c.restore();
        }
    }

    static final class Power extends Button {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        boolean active,paused;
        Power(Context context,Runnable action){
            super(context);
            setPadding(0,0,0,0);setBackground(null);setStateListAnimator(null);setElevation(0);
            setFilterTouchesWhenObscured(true);
            setOnClickListener(v->action.run());
        }
        void mode(String action,boolean running,boolean waiting){
            setContentDescription(action);active=running;paused=waiting;
            invalidate();
        }
        @Override protected void onDraw(Canvas c){
            float scale=Math.min(getHeight(),getWidth())/238f;
            c.save();c.translate(getWidth()/2f,getHeight()/2f);c.scale(scale,scale);
            p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(1);p.setStrokeCap(Paint.Cap.ROUND);
            p.setColor(active?0xff646464:0xff363636);c.drawCircle(0,0,117,p);
            p.setColor(active?0xff909090:0xff484848);c.drawCircle(0,0,101,p);
            p.setColor(isFocused()||active?WHITE:0xff626262);p.setStrokeWidth(isFocused()?3:1);
            c.drawCircle(0,0,84,p);
            p.setStyle(Paint.Style.FILL);p.setColor(0xff898989);c.drawCircle(-82,-83,3.8f,p);
            p.setColor(0xffbbbbbb);c.drawCircle(86,53,3.3f,p);
            p.setColor(isPressed()?0xffbdbdbd:WHITE);c.drawCircle(0,0,isPressed()?66:69,p);
            p.setColor(PAPER);p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(5.5f);
            if(paused){
                c.drawLine(-13,-20,-13,20,p);c.drawLine(-13,-20,20,0,p);c.drawLine(-13,20,20,0,p);
            }else{
                c.drawArc(-23,-21,23,25,-57,294,false,p);
                c.drawLine(0,-24,0,0,p);
            }
            c.restore();
        }
    }
}
