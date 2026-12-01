namespace Luma.Host.Services;

/// <summary>Only installed fixed scripts; file names are COM arguments, never executable source.</summary>
internal static class AdobeActionTemplates
{
    private const string Registry = "var registry=$.global.__lumaActionDocs||($.global.__lumaActionDocs={keys:[],docs:{}});";
    internal const string Capture = Registry + "if(!app.documents.length)throw new Error('No target document');var key=arguments[0];while(registry.keys.length>=128)delete registry.docs[registry.keys.shift()];registry.keys.push(key);registry.docs[key]=app.activeDocument;'captured';";
    internal const string Verify = Registry + "if(!app.documents.length || app.activeDocument!=registry.docs[arguments[0]])throw new Error('Target document changed');'current';";
    internal const string Open = """
        (function(){var f=new File(arguments[0]);if(!f.exists)throw new Error('Source missing');
        var d=app.open(f);if(!d || File(d.fullName).fsName.toLowerCase()!=f.fsName.toLowerCase())throw new Error('Document not verified');
        var r=$.global.__lumaActionDocs||($.global.__lumaActionDocs={keys:[],docs:{}});while(r.keys.length>=128)delete r.docs[r.keys.shift()];r.keys.push(arguments[1]);r.docs[arguments[1]]=d;
        return 'opened';}).apply(null,arguments);
        """;
    internal const string PhotoshopLayer = """
        (function(){if(!app.documents.length)throw new Error('No target document');
        var target=$.global.__lumaActionDocs.docs[arguments[3]], oldDialogs=app.displayDialogs, source=null, temporary=null;
        if(!target || app.activeDocument!=target)throw new Error('Target document changed');
        try {app.displayDialogs=DialogModes.NO;source=app.open(new File(arguments[0]));
        if(source==target)throw new Error('Source is target');
        temporary=source.duplicate('Luma import temporary',true);
        var copied=temporary.activeLayer.duplicate(target,ElementPlacement.PLACEATBEGINNING);
        app.activeDocument=target;copied.name=decodeURI(new File(arguments[0]).name);
        if(!copied.id)throw new Error('Layer identity unavailable');return String(copied.id);
        }finally{try{if(temporary)temporary.close(SaveOptions.DONOTSAVECHANGES);app.activeDocument=target;}finally{app.displayDialogs=oldDialogs;}}).apply(null,arguments);
        """;
    internal const string PhotoshopSmart = """
        (function(){if(!app.documents.length)throw new Error('No target document');
        var target=$.global.__lumaActionDocs.docs[arguments[3]];
        if(!target || app.activeDocument!=target)throw new Error('Target document changed');
        var before=target.activeLayer.id, oldDialogs=app.displayDialogs;
        try{app.displayDialogs=DialogModes.NO;var d=new ActionDescriptor();d.putPath(charIDToTypeID('null'),new File(arguments[0]));
        executeAction(charIDToTypeID('Plc '),d,DialogModes.NO);
        if(app.activeDocument!=target || target.activeLayer.id==before || target.activeLayer.kind!=LayerKind.SMARTOBJECT)throw new Error('Smart object not verified');
        target.activeLayer.name=decodeURI(new File(arguments[0]).name);return String(target.activeLayer.id);
        }finally{app.displayDialogs=oldDialogs;}}).apply(null,arguments);
        """;
    internal const string IllustratorPlace = """
        (function(){if(!app.documents.length)throw new Error('No target document');
        var d=$.global.__lumaActionDocs.docs[arguments[3]], f=new File(arguments[0]), oldLevel=app.userInteractionLevel;
        if(!d || app.activeDocument!=d)throw new Error('Target document changed');
        try {app.userInteractionLevel=UserInteractionLevel.DONTDISPLAYALERTS;
        if(d.pageItems.length>10000)throw new Error('Too many objects for bounded verification');
        var existing={};for(var i=0;i<d.pageItems.length;i++)existing[d.pageItems[i].uuid]=true;
        var p=d.placedItems.add();p.file=f;p.name=arguments[2];
        var r=d.artboards[d.artboards.getActiveArtboardIndex()].artboardRect;
        var scale=Math.min(1,(r[2]-r[0])/p.width,(r[1]-r[3])/p.height)*100;
        if(scale<100)p.resize(scale,scale);
        p.position=[(r[0]+r[2]-p.width)/2,(r[1]+r[3]+p.height)/2];
        if(arguments[1]=='aiEmbedded'){
        var before=d.placedItems.length;p.embed();
        if(d.placedItems.length>=before)throw new Error('Embedding not verified');
        var added=[];if(d.pageItems.length>10000)throw new Error('Too many objects to verify');
        for(var i=0;i<d.pageItems.length;i++)if(!existing[d.pageItems[i].uuid])added.push(d.pageItems[i].uuid);
        if(added.length)return added.join(',');
        throw new Error('Embedded object identity unavailable');
        }
        if(p.file.fsName.toLowerCase()!=f.fsName.toLowerCase() || !p.uuid || typeof p.uuid!='string')throw new Error('Link identity not verified');return p.uuid;
        }finally{app.userInteractionLevel=oldLevel;}}).apply(null,arguments);
        """;
}
