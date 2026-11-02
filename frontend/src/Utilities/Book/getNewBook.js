import getNewAuthor from 'Utilities/Author/getNewAuthor';

function getNewBook(book, payload) {
  const {
    monitor = 'none',
    searchForNewBook = false
  } = payload;

  if (!('id' in book.author) || book.author.id === 0) {
    getNewAuthor(book.author, payload);

    if (payload.monitor === 'specificBook') {
      delete book.author.addOptions.monitor;
      book.author.addOptions.booksToMonitor = [book.foreignBookId];
    }
  }

  book.addOptions = {
    searchForNewBook
  };
  book.monitored = monitor !== 'none';

  return book;
}

export default getNewBook;
