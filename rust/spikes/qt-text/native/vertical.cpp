// Retained saved-page layout: app/ui/canvas/text/{vertical_layout,metrics}.py.
#include <QtGui/QTextFrame>
#include <vector>

namespace SavedVertical {
struct Style {
    QFont font;
    QFontMetricsF fm;
    QRectF tight, standard;
    double space;
    // Match Python's QString overload; the QChar overload rounds fractional advances differently.
    explicit Style(const QTextCharFormat &format) : font(format.font()), fm(font), space(fm.horizontalAdvance(QStringLiteral(" "))) {
        const auto wood=fm.tightBoundingRect(QString::fromUtf8("木")), ah=fm.tightBoundingRect(QString::fromUtf8("啊"));
        tight=QRectF(std::min(wood.left(),ah.left()),wood.top(),std::max(wood.right(),ah.right())-std::min(wood.left(),ah.left()),wood.height());
        const auto w=fm.boundingRect(QString::fromUtf8("木")), a=fm.boundingRect(QString::fromUtf8("啊"));
        standard=QRectF(std::min(w.left(),a.left()),w.top(),std::max(w.right(),a.right())-std::min(w.left(),a.left()),w.height());
    }
    QRectF precise(const QString &text,const QTextLine &line,double shift) const {
        QPainterPath path; double x=-shift;
        for (const auto point:text.toUcs4()) { const char32_t scalar=point; const auto c=QString::fromUcs4(&scalar,1); path.addText(QPointF(x,line.ascent()),font,c); x+=fm.horizontalAdvance(c); }
        const auto r=path.boundingRect();
        return QRectF(std::max(0.0,r.x()),std::max(0.0,r.y()),std::max(1.0,r.width()),std::max(1.0,r.height()));
    }
};
// Unicode 15.0.0 Na/H intervals from the retained Python unicodedata policy.
static bool narrow(ushort c) {
    return (c >= 0x0020 && c <= 0x007e) ||
        (c >= 0x00a2 && c <= 0x00a3) ||
        (c >= 0x00a5 && c <= 0x00a6) ||
        (c >= 0x00ac && c <= 0x00ac) ||
        (c >= 0x00af && c <= 0x00af) ||
        (c >= 0x20a9 && c <= 0x20a9) ||
        (c >= 0x27e6 && c <= 0x27ed) ||
        (c >= 0x2985 && c <= 0x2986) ||
        (c >= 0xff61 && c <= 0xffbe) ||
        (c >= 0xffc2 && c <= 0xffc7) ||
        (c >= 0xffca && c <= 0xffcf) ||
        (c >= 0xffd2 && c <= 0xffd7) ||
        (c >= 0xffda && c <= 0xffdc) ||
        (c >= 0xffe8 && c <= 0xffee);
}
enum Rule { Upright, Center, Edge, Rotate };
static bool centered(QChar c) { return QString::fromUtf8("。．，、·：；！？").contains(c); }
static Rule rule(QChar c) {
    if(c.category()==QChar::Punctuation_Open || c.category()==QChar::Punctuation_Close) return Edge;
    if(narrow(c.unicode()) && !c.isLetterOrNumber()) return Rotate;
    return centered(c)?Center:Upright;
}
struct Line {
    QTextLine qt;
    Style style;
    int effective,left=0,right=0;
    double height=0,extra=0,width=0;
    QPointF offset;
    Line(QTextLine q,const QString &text,int start,const QTextCharFormat &format) : qt(q),style(format),effective(start) {
        auto part=text.mid(start,q.textLength()); part.remove('\n');
        while(left<part.size() && part[left].isSpace()) ++left;
        while(right<part.size() && part[part.size()-1-right].isSpace()) ++right;
        effective+=left;
        if(effective<text.size()) {
            const auto c=text[effective]; extra=style.tight.height()*(1.15-1.0);
            const auto r=rule(c);
            const double base=(r==Edge||r==Rotate)?qt.naturalTextWidth()-left*style.space:
                (r==Center?style.fm.tightBoundingRect(c).height()+style.fm.descent():style.tight.height());
            height=std::max(0.0,base+extra);
        } else if(start<text.size()) height=style.tight.height()+style.fm.descent();
        else { effective=-1; extra=style.tight.height()*(1.15-1.0); height=std::max(0.0,style.tight.height()+extra); }
    }
    double position(double x,double y,double available,double column) {
        qt.setPosition(QPointF(x,y)); width=column;
        for(int i=0;i<left;++i) y=std::min(available-height,y+style.space);
        y+=height;
        for(int i=0;i<right;++i) y=std::min(y+style.space,available);
        for(int i=1;i<qt.textLength()-left-right;++i) y=std::min(y+height,available);
        return y;
    }
    void locate(const QString &text) {
        if(qt.textLength()==0 || effective<0 || effective>=text.size()) return;
        const auto c=text[effective]; const auto r=rule(c);
        const auto act=style.precise(text.mid(qt.textStart(),qt.textLength()),qt,left*style.space);
        double x=0,y=0;
        if(r==Edge||r==Rotate) {
            y=-act.y()-act.height(); x=-act.x();
            if(r==Edge) { if(c.category()==QChar::Punctuation_Open) y-=width-act.height(); }
            else y-=(width-act.height())/2;
            if(c.isLetter()) { y=-qt.ascent()-(width-style.fm.capHeight())/2; x=0; }
        } else if(r==Center) {
            y=-act.y(); x=-act.x()+(width-act.width())/2;
            if(centered(c) && c!=QChar(0xff01) && c!=QChar(0xff1f)) y+=(style.fm.tightBoundingRect(c).height()+style.fm.descent()-act.height())/2;
        } else {
            y=std::min(style.standard.top()-style.tight.top(),-style.tight.top()-qt.ascent());
            x=-act.x()+(width-act.width())/2;
        }
        offset=QPointF(x,y);
    }
    void draw(QPainter *p,const QString &text) const {
        if(qt.textLength()==0) return;
        if(effective<0 || effective>=text.size()) { qt.draw(p,QPointF()); return; }
        const auto r=rule(text[effective]);
        if(r==Edge||r==Rotate) {
            const double x=qt.x(),y=qt.y(); const QTransform t(0,1,-1,0,x+y,y-x);
            p->setTransform(t,true); qt.draw(p,offset); p->setTransform(t.inverted(),true);
        } else qt.draw(p,offset);
    }
};
class Layout final : public QAbstractTextDocumentLayout {
public:
    double maxWidth=0,maxHeight=0,userWidth=0,userHeight=0,spacing;
    bool autoHeight=true;
    struct Block { QTextBlock qt; std::vector<Line> lines; double left=0,right=0,height=0; };
    std::vector<Block> blocks;
    Layout(QTextDocument *d,double s):QAbstractTextDocumentLayout(d),spacing(s) {}
    void setSize(double w,double h) { userWidth=maxWidth=w; userHeight=maxHeight=h; if(h>0)autoHeight=false; updateLayout(); }
    void updateLayout() {
        const double margin=document()->documentMargin();
        for(int pass=0;pass<5;++pass) {
            std::vector<Block> candidate; double x=maxWidth-margin,minimum=0; bool first=true;
            const double available=std::max(maxHeight-2*margin,0.0)+margin;
            for(auto b=document()->begin();b.isValid();b=b.next()) {
                Block node; node.qt=b; node.right=x; const QString text=b.text();
                std::vector<QTextCharFormat> formats; double ideal=-1;
                for(auto it=b.begin();!it.atEnd();++it) {
                    const auto f=it.fragment(); const Style s(f.charFormat()); ideal=std::max(ideal,s.standard.width());
                    for(int n=0;n<f.length();++n) formats.push_back(f.charFormat());
                }
                if(ideal<0)ideal=Style(b.charFormat()).tight.width();
                b.clearLayout(); auto *tl=b.layout(); auto option=document()->defaultTextOption(); option.setWrapMode(QTextOption::WrapAnywhere); tl->setTextOption(option); tl->beginLayout();
                std::vector<Line> column; double y=margin;
                auto finish=[&]() {
                    if(column.empty())return;
                    double width=0; for(const auto &l:column)width=std::max(width,l.style.tight.width());
                    x-=width*(first?1.0:spacing); double pos=margin;
                    for(auto &l:column) { pos=l.position(x,pos,available,width); node.height=std::max(node.height,pos); node.lines.push_back(std::move(l)); }
                    column.clear();
                };
                int start=0;
                while(start<=text.size()) {
                    auto q=tl->createLine(); if(!q.isValid())break;
                    q.setLineWidth(text.isEmpty()?Style(b.charFormat()).tight.width():ideal); q.setNumColumns(1);
                    int effective=start; while(effective<text.size() && text[effective].isSpace())++effective;
                    const auto format=formats.empty()||start>=text.size()?b.charFormat():formats[std::min(effective,static_cast<int>(formats.size())-1)];
                    Line line(q,text,start,format); const double bottom=y+line.height;
                    if(bottom-std::max(line.extra,0.0)>available) {
                        if(start==0 && b==document()->firstBlock())minimum=margin+line.height;
                        minimum=std::max(minimum,bottom+margin); finish(); y=margin; first=false;
                    }
                    y+=line.height; const int length=q.textLength(); column.push_back(std::move(line)); start+=length;
                    if(start>=text.size())break;
                }
                finish(); tl->endLayout(); node.left=x; minimum=std::max(minimum,node.height+margin);
                if(node.height>available-margin)minimum=std::max(minimum,node.height+2*margin);
                candidate.push_back(std::move(node)); first=false;
            }
            const double needed=std::max(maxWidth-x+2*margin,userWidth); bool enlarged=false;
            if(maxWidth>needed*1.2 && maxWidth>userWidth) {maxWidth=needed;enlarged=true;}
            else if(x<margin) {maxWidth+=margin-x;enlarged=true;}
            if(minimum>available && autoHeight) {maxHeight=minimum+margin;enlarged=true;}
            if(!enlarged) {blocks=std::move(candidate);break;}
        }
        for(auto &b:blocks)for(auto &l:b.lines)l.locate(b.qt.text());
        emit documentSizeChanged(documentSize());
    }
    void draw(QPainter *p,const PaintContext &) override {p->save();for(const auto &b:blocks)for(const auto &l:b.lines)l.draw(p,b.qt.text());p->restore();}
    int hitTest(const QPointF &,Qt::HitTestAccuracy) const override {return -1;}
    int pageCount() const override {return 1;}
    QSizeF documentSize() const override {return QSizeF(maxWidth,maxHeight);}
    QRectF blockBoundingRect(const QTextBlock &b) const override {for(const auto &n:blocks)if(n.qt==b)return QRectF(n.left,0,n.right-n.left,n.height);return {};}
    QRectF frameBoundingRect(QTextFrame *) const override {return QRectF(0,0,std::max(document()->pageSize().width(),maxWidth),2147483647);}
protected:
    void documentChanged(int,int,int) override {updateLayout();}
};
}

