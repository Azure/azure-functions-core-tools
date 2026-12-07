const { app } = require('@azure/functions');

app.eventGrid('EventGridFunction', {
    handler: (event, context) => {
        context.log('Processed Event Grid event:', event);
    }
});
